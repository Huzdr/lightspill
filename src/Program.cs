using System.IO;
using System.Windows;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Lightspill;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("Збій: " + e.ExceptionObject);
        if (args.Contains("--selftest")) return SelfTest.Run();

        // другий запуск лише показує вікно першого
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, "Lightspill-show", out bool first);
        if (!first) { show.Set(); return 0; }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown, ThemeMode = ThemeMode.Dark };
        Config cfg;
        try { cfg = Config.Load(); }
        catch (Exception e)
        {
            MessageBox.Show(L.T("Не вдалося прочитати налаштування: ", "Could not read the settings: ") + Config.FilePath + "\n\n" + e.Message, "Lightspill");
            return 1;
        }
        L.Set(cfg.Language);
        Autostart.Adopt();

        using var shell = new Shell(app, cfg);
        ThreadPool.RegisterWaitForSingleObject(show, (_, _) => app.Dispatcher.BeginInvoke(shell.ShowWindow), null, -1, false);
        if (!args.Contains("--tray") || cfg.Port == "") shell.ShowWindow();
        app.Run();
        return 0;
    }
}

/// Тримає разом налаштування, рушій, іконку в треї та вікно.
sealed class Shell : IDisposable
{
    readonly Application _app;
    readonly Forms.NotifyIcon _tray;
    readonly System.Windows.Threading.DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(500) };
    MainWindow? _window;

    public Config Config { get; }
    public Engine Engine { get; }
    public Lamp Lamp { get; }

    public Shell(Application app, Config config)
    {
        _app = app;
        Config = config;
        Engine = new Engine(config.Snapshot());
        Engine.Start();
        Lamp = new Lamp(Engine);
        Lamp.Start();

        _save.Tick += (_, _) => Save();
        _tray = new Forms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
            Text = "Lightspill",
            ContextMenuStrip = BuildMenu(),
            Visible = true,
        };
        _tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) ShowWindow(); };
        app.SessionEnding += (_, _) => { Lamp.Dark = true; Dispose(); }; // гасимо стрічку й лампу при вимкненні ПК
        SystemEvents.PowerModeChanged += OnPower;
    }

    /// Лампа має власне живлення, тому на час сну ПК її треба погасити окремо.
    void OnPower(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) { Lamp.Dark = true; Thread.Sleep(150); }
        else if (e.Mode == PowerModes.Resume) Lamp.Dark = false;
    }

    Forms.ContextMenuStrip BuildMenu()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(L.T("Налаштування", "Settings"), null, (_, _) => ShowWindow());
        var on = new Forms.ToolStripMenuItem(L.T("Підсвітка увімкнена", "Lights on"), null, (_, _) => { Config.Enabled = !Config.Enabled; Changed(); });
        menu.Items.Add(on);
        var front = new Forms.ToolStripMenuItem(L.T("Переднє світло лампи", "Lamp front light"), null, (_, _) => Lamp.SetFront(!Lamp.Front));
        menu.Items.Add(front);
        menu.Items.Add(new Forms.ToolStripSeparator());
        var modes = ModeItem.All().Select(m => new Forms.ToolStripMenuItem(m.Name, null, (_, _) => { Config.Mode = m.Mode; Changed(); }) { Tag = m.Mode }).ToArray();
        menu.Items.AddRange(modes);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(L.T("Вихід", "Exit"), null, (_, _) => _app.Shutdown());
        menu.Opening += (_, _) =>
        {
            on.Checked = Config.Enabled;
            front.Visible = Lamp.State == LampState.Running;
            front.Checked = Lamp.Front;
            foreach (var m in modes) m.Checked = (LightMode)m.Tag! == Config.Mode;
        };
        return menu;

        void Changed() { Config.Refresh(); Apply(); }
    }

    /// Віддати поточні налаштування рушію одразу, на диск — коли зміни вщухнуть.
    public void Apply()
    {
        Engine.Config = Config.Snapshot();
        _save.Stop(); _save.Start();
    }

    void Save()
    {
        _save.Stop();
        try { Config.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Write("Налаштування не збережено: " + e.Message);
            MessageBox.Show(L.T("Не вдалося зберегти налаштування. Перенеси Lightspill.exe у теку, куди можна писати, наприклад у Документи.",
                                "Could not save the settings. Move Lightspill.exe to a folder you can write to, such as Documents.") + "\n\n" + e.Message, "Lightspill");
        }
    }

    public void ShowWindow()
    {
        if (_window == null)
        {
            _window = new MainWindow(this);
            _window.Closed += (_, _) => { _window = null; Engine.Test = false; };
        }
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    public void SetLanguage()
    {
        L.Set(Config.Language);
        var old = _tray.ContextMenuStrip;
        _tray.ContextMenuStrip = BuildMenu();
        old?.Dispose();
        _window?.Close();
        ShowWindow();
    }

    public void Dispose()
    {
        if (_save.IsEnabled) Save();
        _tray.Visible = false;
        _tray.Dispose();
        SystemEvents.PowerModeChanged -= OnPower;
        Lamp.Stop();
        Engine.Stop();
        Lamp.Join();
    }
}

sealed record ModeItem(LightMode Mode, string Name, string Hint)
{
    public override string ToString() => Name; // цю назву читає екранний диктор

    public static ModeItem[] All() =>
    [
        new(LightMode.Screen, L.T("Екран", "Screen"), L.T("Повторює краї фільму чи гри", "Follows the edges of a film or game")),
        new(LightMode.Static, L.T("Колір", "Color"), L.T("Рівне світло одного кольору", "Steady light in one color")),
        new(LightMode.Breathing, L.T("Дихання", "Breathing"), L.T("Колір плавно яскравішає і тьмяніє", "Your color slowly swells and fades")),
        new(LightMode.Rainbow, L.T("Веселка", "Rainbow"), L.T("Кольори біжать по стрічці", "Colors travel along the strip")),
    ];
}

/// Автозапуск через стандартний ключ Run поточного користувача.
static class Autostart
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static string Command => $"\"{Environment.ProcessPath}\" --tray";

    /// До версії 2.0 програма звалась Zagrava: її запис запускав би стару копію, і вона забирала б порт.
    public static void Adopt()
    {
        using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key);
        if (k.GetValue("Zagrava") == null) return;
        Enabled = true;
        k.DeleteValue("Zagrava", false);
    }

    public static bool Enabled
    {
        get { using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue("Lightspill") as string == Command; }
        set
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key);
            if (value) k.SetValue("Lightspill", Command); else k.DeleteValue("Lightspill", false);
        }
    }
}
