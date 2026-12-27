using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO.Ports;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Zagrava;

sealed partial class MainWindow : Window
{
    const string Repo = "https://github.com/Huzdr/zagrava";
    sealed record Item(object Value, string Name) { public override string ToString() => Name; }

    readonly Shell _shell;
    readonly ObservableCollection<string> _ports = [];
    readonly DispatcherTimer _status = new() { Interval = TimeSpan.FromMilliseconds(250) };

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        int color = 0x161414; // 35 = DWMWA_CAPTION_COLOR, BGR; на Windows 10 просто не спрацює
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 35, ref color, 4);
    }

    public int Page { get => Nav.SelectedIndex; set => Nav.SelectedIndex = value; }

    public MainWindow(Shell shell)
    {
        _shell = shell;
        InitializeComponent();
        var cfg = shell.Config;

        Modes.ItemsSource = ModeItem.All();
        Ports.ItemsSource = _ports;
        OnPorts(null, EventArgs.Empty);
        Bauds.ItemsSource = new[] { 9600, 38400, 57600, 115200, 230400, 250000, 460800, 500000, 921600, 1000000, 2000000, cfg.Baud }.Distinct().Order().ToArray();
        Orders.ItemsSource = new[] { "RGB", "RBG", "GRB", "GBR", "BRG", "BGR" };
        Corners.ItemsSource = new Item[]
        {
            new(Corner.BottomLeft, L.T("Знизу зліва", "Bottom left")), new(Corner.TopLeft, L.T("Зверху зліва", "Top left")),
            new(Corner.TopRight, L.T("Зверху справа", "Top right")), new(Corner.BottomRight, L.T("Знизу справа", "Bottom right")),
        };
        Directions.ItemsSource = new Item[]
        {
            new(false, L.T("За годинником", "Clockwise")), new(true, L.T("Проти годинника", "Counterclockwise")),
        };
        var screens = System.Windows.Forms.Screen.AllScreens.Select((s, i) =>
            new Item(s.DeviceName, $"{i + 1}: {s.Bounds.Width}×{s.Bounds.Height}" + (s.Primary ? L.T(" (основний)", " (primary)") : "")));
        Monitors.ItemsSource = screens.Prepend(new Item("", L.T("Основний екран", "Primary display"))).ToArray();
        Languages.ItemsSource = new Item[] { new("", L.T("Як у Windows", "Same as Windows")), new("uk", "Українська"), new("en", "English") };
        About.Hint = L.T("Версія ", "Version ") + typeof(Program).Assembly.GetName().Version!.ToString(3);
        AutoBox.IsChecked = Autostart.Enabled;

        DataContext = cfg;
        View.Engine = shell.Engine;
        Page = cfg.Port == "" ? 1 : 0; // новачкові спершу треба вибрати порт

        // будь-яка зміна в полях одразу йде на стрічку
        AddHandler(RangeBase.ValueChangedEvent, new RoutedPropertyChangedEventHandler<double>((_, _) => Changed()));
        AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler((_, e) => { if (e.OriginalSource != Nav) Changed(); }));
        AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, _) => Changed()));
        AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler((_, _) => Changed()));
        AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, e) => { if (e.OriginalSource != HexBox) Changed(); }));
        AddHandler(LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) =>
        {
            if (e.OriginalSource is not TextBox) return;
            // показати виправлені значення, якщо вписали щось поза межами
            Dispatcher.BeginInvoke(() => { cfg.Normalize(); cfg.Refresh(); Changed(); });
        }));
        cfg.PropertyChanged += OnConfig;
        Closed += (_, _) => { cfg.PropertyChanged -= OnConfig; _status.Stop(); };

        _status.Tick += (_, _) => ShowStatus();
        _status.Start();
        ShowStatus();
        ShowRows();
    }

    void OnConfig(object? sender, EventArgs e) => ShowRows();

    bool _pending;
    void Changed()
    {
        // прив'язки оновлюють Config трохи пізніше за подію, тому чекаємо кінця її обробки
        if (_pending) return;
        _pending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _pending = false;
            ShowRows();
            bool language = _shell.Config.Language != _shell.Engine.Config.Language;
            _shell.Apply();
            if (language) _shell.SetLanguage();
        });
    }

    void ShowRows()
    {
        var mode = _shell.Config.Mode;
        ColorRow.Visibility = mode is LightMode.Static or LightMode.Breathing ? Visibility.Visible : Visibility.Collapsed;
        SpeedRow.Visibility = mode is LightMode.Breathing or LightMode.Rainbow ? Visibility.Visible : Visibility.Collapsed;
    }

    void ShowStatus()
    {
        var cfg = _shell.Engine.Config;
        StatusText.Text = _shell.Engine.State switch
        {
            State.Running => _shell.Engine.Test ? L.T("Перевірка стрічки", "Strip test") : L.T("Працює", "Running"),
            State.Off => L.T("Вимкнено", "Off"),
            State.NoPort => L.T("Вибери порт контролера", "Choose the controller port"),
            State.PortMissing => L.T($"{cfg.Port} не знайдено", $"{cfg.Port} not found"),
            State.PortBusy => L.T($"{cfg.Port} зайнятий іншою програмою", $"{cfg.Port} is used by another app"),
            State.ScreenError => L.T("Екран недоступний", "Screen unavailable"),
            State.NoLeds => L.T("Вкажи кількість діодів", "Set the LED count"),
            _ => L.T("Підключення…", "Connecting…"),
        };
        StatusInfo.Text = _shell.Engine.State switch
        {
            State.PortMissing => L.T("Перевір кабель", "Check the cable"),
            State.PortBusy => L.T("Закрий її, і підсвітка підключиться сама", "Close it and the lights will reconnect"),
            State.NoPort or State.NoLeds => L.T("На сторінці «Стрічка»", "On the Strip page"),
            State.Running => L.T($"{cfg.Port}, діодів: {cfg.Count}, {_shell.Engine.Fps} к/с", $"{cfg.Port}, {cfg.Count} LEDs, {_shell.Engine.Fps} fps"),
            _ => "",
        };
    }

    void OnNav(object sender, SelectionChangedEventArgs e)
    {
        for (int i = 0; i < Pages.Children.Count; i++)
            Pages.Children[i].Visibility = i == Nav.SelectedIndex ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnPorts(object? sender, EventArgs e)
    {
        var now = SerialPort.GetPortNames().Append(_shell.Config.Port).Where(p => p != "").Distinct()
            .OrderBy(p => p.Length).ThenBy(p => p).ToArray();
        foreach (var gone in _ports.Except(now).ToArray()) _ports.Remove(gone);
        foreach (var p in now.Except(_ports).ToArray()) _ports.Add(p);
    }

    void OnPicked(object? sender, EventArgs e) { _shell.Config.Refresh(); Changed(); }

    void OnEnter(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) HexBox.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
    }

    void OnTest(object sender, RoutedEventArgs e) => _shell.Engine.Test = TestBox.IsChecked == true;

    void OnAutostart(object sender, RoutedEventArgs e)
    {
        if (Autostart.Enabled != AutoBox.IsChecked) Autostart.Enabled = AutoBox.IsChecked == true;
    }

    void OnFolder(object sender, RoutedEventArgs e) => Process.Start("explorer.exe", $"\"{AppContext.BaseDirectory.TrimEnd('\\')}\"");
    void OnGitHub(object sender, RoutedEventArgs e) => Process.Start(new ProcessStartInfo(Repo) { UseShellExecute = true });
}
