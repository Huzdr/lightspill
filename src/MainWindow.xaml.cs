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

    sealed record BackItem(LampBack Mode, string Name, string Hint) { public override string ToString() => Name; }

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
        Backs.ItemsSource = new BackItem[]
        {
            new(LampBack.Strip, L.T("Як стрічка", "Like the strip"), L.T("Повторює середину верху в усіх режимах", "Follows the middle of the top side in every mode")),
            new(LampBack.Color, L.T("Окремий колір", "Its own color"), L.T("Рівне світло, яке не залежить від стрічки", "Steady light that ignores the strip")),
            new(LampBack.Own, L.T("Без змін", "Leave it"), L.T("Світить так, як налаштовано пультом", "Stays as set with the remote")),
        };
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
        AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, e) => { if (e.OriginalSource != HexBox && e.OriginalSource != LampHexBox) Changed(); }));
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
        BoostRow.Visibility = mode == LightMode.Screen ? Visibility.Visible : Visibility.Collapsed;
        var back = _shell.Config.LampBack;
        BackPanel.Visibility = _shell.Config.Lamp ? Visibility.Visible : Visibility.Collapsed;
        LampColorRow.Visibility = back == LampBack.Color ? Visibility.Visible : Visibility.Collapsed;
        LampBrightRow.Visibility = back != LampBack.Own ? Visibility.Visible : Visibility.Collapsed;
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
        var lamp = _shell.Lamp;
        FrontRow.Visibility = FrontBrightRow.Visibility = FrontKelvinRow.Visibility = lamp.State == LampState.Running ? Visibility.Visible : Visibility.Collapsed;
        FrontBrightRow.IsEnabled = FrontKelvinRow.IsEnabled = lamp.Front; // вимкнене світло лампа не налаштовує
        FrontBrightRow.Opacity = FrontKelvinRow.Opacity = lamp.Front ? 1 : 0.4;
        _showing = true;
        FrontBox.IsChecked = lamp.Front;
        FrontBrightS.Value = lamp.FrontBright;
        FrontKelvinS.Value = lamp.FrontKelvin;
        _showing = false;
        LampRow.Hint = lamp.State switch
        {
            LampState.Running => L.T("Підключено", "Connected"),
            LampState.Searching => L.T("Шукаю лампу в мережі…", "Looking for the lamp on your network…"),
            LampState.NotFound => L.T("Не знайдено. Увімкни для лампи LAN Control у застосунку Yeelight і перевір, що вона в одній мережі з ПК.",
                                      "Not found. Turn on LAN Control for the lamp in the Yeelight app and check that it is on the same network as this PC."),
            _ => L.T("Керувати переднім світлом і задньою підсвіткою лампи", "Control the front and back light of the lamp"),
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
        if (e.Key == Key.Enter) ((TextBox)sender).MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
    }

    void OnTest(object sender, RoutedEventArgs e) => _shell.Engine.Test = TestBox.IsChecked == true;

    bool _showing; // вікно лише показує стан лампи, ніхто нічого не натискав
    void OnFront(object sender, RoutedEventArgs e)
    {
        if (!_showing) _shell.Lamp.SetFront(FrontBox.IsChecked == true);
    }

    void OnFrontBright(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_showing && IsLoaded) _shell.Lamp.SetFrontBright((int)e.NewValue);
    }

    void OnFrontKelvin(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_showing && IsLoaded) _shell.Lamp.SetFrontKelvin((int)e.NewValue);
    }

    void OnAutostart(object sender, RoutedEventArgs e)
    {
        if (Autostart.Enabled != AutoBox.IsChecked) Autostart.Enabled = AutoBox.IsChecked == true;
    }

    void OnFolder(object sender, RoutedEventArgs e) => Process.Start("explorer.exe", $"\"{AppContext.BaseDirectory.TrimEnd('\\')}\"");
    void OnGitHub(object sender, RoutedEventArgs e) => Process.Start(new ProcessStartInfo(Repo) { UseShellExecute = true });
}
