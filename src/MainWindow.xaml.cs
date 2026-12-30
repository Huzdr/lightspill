using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO.Ports;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Lightspill;

sealed partial class MainWindow : Window
{
    const string Repo = "https://github.com/Huzdr/lightspill";
    sealed record Item(object Value, string Name) { public override string ToString() => Name; }

    sealed record BackItem(LampBack Mode, string Name, string Hint) { public override string ToString() => Name; }

    sealed record ModeTile(LightMode Mode, string Name, string Hint, Brush Glow) { public override string ToString() => Name; }

    static readonly Brush ScreenGlow = Across("#3F6BFF", "#A63FD0", "#FF7A4C"), RainbowGlow = Across("#FF4D4D", "#FFC83D", "#46D765", "#3FA2FF", "#B45CFF");
    readonly SolidColorBrush _own = new(), _ownDim = new() { Opacity = 0.55 }; // вибраний колір на плитках «Колір» і «Дихання»

    readonly Shell _shell;
    readonly ObservableCollection<string> _ports = [];
    readonly DispatcherTimer _status = new() { Interval = TimeSpan.FromMilliseconds(250) };

    static readonly Brush Shade = new SolidColorBrush(Color.FromArgb(0xD0, 0x12, 0x11, 0x18));

    static LinearGradientBrush Across(params string[] colors) => new(new GradientStopCollection(
        colors.Select((c, i) => new GradientStop((Color)ColorConverter.ConvertFromString(c), i / (colors.Length - 1.0)))), 0);

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        int round = 2; // 33 = DWMWA_WINDOW_CORNER_PREFERENCE; на Windows 10 просто не спрацює
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 33, ref round, 4);
    }

    public MainWindow(Shell shell)
    {
        _shell = shell;
        InitializeComponent();
        (Width, Height) = (Math.Min(Width, SystemParameters.WorkArea.Width), Math.Min(Height, SystemParameters.WorkArea.Height));
        var cfg = shell.Config;

        Modes.ItemsSource = ModeItem.All().Select(m => new ModeTile(m.Mode, m.Name, m.Hint, m.Mode switch
        {
            LightMode.Screen => ScreenGlow, LightMode.Static => _own, LightMode.Breathing => _ownDim, _ => RainbowGlow,
        })).ToArray();
        Backs.ItemsSource = new BackItem[]
        {
            new(LampBack.Strip, L.T("Як стрічка", "Like strip"), L.T("Повторює середину верху в усіх режимах", "Follows the middle of the top side in every mode")),
            new(LampBack.Color, L.T("Свій колір", "Own color"), L.T("Рівне світло, яке не залежить від стрічки", "Steady light that ignores the strip")),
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
        About.Text = typeof(Program).Assembly.GetName().Version!.ToString(3);
        AutoBox.IsChecked = Autostart.Enabled;

        DataContext = cfg;
        View.Engine = shell.Engine;

        // будь-яка зміна в полях одразу йде на стрічку
        AddHandler(RangeBase.ValueChangedEvent, new RoutedPropertyChangedEventHandler<double>((_, _) => Changed()));
        AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler((_, _) => Changed()));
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
        BoostRow.Visibility = DepthRow.Visibility = mode == LightMode.Screen ? Visibility.Visible : Visibility.Collapsed;
        Monitors.Visibility = mode == LightMode.Screen && (Monitors.Items.Count > 2 || _shell.Config.Monitor != "") ? Visibility.Visible : Visibility.Collapsed;
        try { _own.Color = _ownDim.Color = (Color)ColorConverter.ConvertFromString(_shell.Config.Color); } catch (FormatException) { } // код ще дописують
        var back = _shell.Config.LampBack;
        FrontPanel.Visibility = BackPanel.Visibility = _shell.Config.Lamp ? Visibility.Visible : Visibility.Collapsed;
        LampColorRow.Visibility = back == LampBack.Color ? Visibility.Visible : Visibility.Collapsed;
        LampBrightRow.Visibility = back != LampBack.Own ? Visibility.Visible : Visibility.Collapsed;
    }

    void ShowStatus()
    {
        var cfg = _shell.Engine.Config;
        (StatusText.Text, StatusInfo.Text) = _shell.Engine.State switch
        {
            State.NoPort => (L.T("Вибери порт контролера", "Choose the controller port"), ""),
            State.PortMissing => (L.T($"{cfg.Port} не знайдено", $"{cfg.Port} not found"), L.T("Перевір кабель", "Check the cable")),
            State.PortBusy => (L.T($"{cfg.Port} зайнятий іншою програмою", $"{cfg.Port} is used by another app"), L.T("Закрий її, і підсвітка підключиться сама", "Close it and the lights will reconnect")),
            State.ScreenError => (L.T("Екран недоступний", "Screen unavailable"), ""),
            State.NoLeds => (L.T("Вкажи кількість діодів", "Set the LED count"), ""),
            State.Connecting => (L.T("Підключення…", "Connecting…"), ""),
            _ => ("", ""),
        };
        Screen.Background = StatusText.Text == "" ? Brushes.Transparent : Shade; // щоб текст читався поверх картинки екрана
        Screen.ToolTip = _shell.Engine.State == State.Running
            ? L.T($"{cfg.Port}, діодів: {cfg.Count}, {_shell.Engine.Fps} к/с", $"{cfg.Port}, {cfg.Count} LEDs, {_shell.Engine.Fps} fps") : null;
        View.ShowZones = DepthRow.IsMouseOver || DepthRow.IsKeyboardFocused;
        View.ShowFirst = StripPanel.IsMouseOver || StripPanel.IsKeyboardFocusWithin || _shell.Engine.Test;
        var lamp = _shell.Lamp;
        FrontPanel.IsEnabled = lamp.State == LampState.Running;
        FrontBrightS.IsEnabled = FrontKelvinS.IsEnabled = lamp.Front; // вимкнене світло лампа не налаштовує
        _showing = true;
        FrontBox.IsChecked = lamp.Front;
        FrontBrightS.Value = lamp.FrontBright;
        FrontKelvinS.Value = lamp.FrontKelvin;
        _showing = false;
        LampInfo.Text = lamp.State switch
        {
            LampState.Searching => L.T("Шукаю лампу в мережі…", "Looking for the lamp on your network…"),
            LampState.NotFound => L.T("Не знайдено. Увімкни для лампи LAN Control у застосунку Yeelight і перевір, що вона в одній мережі з ПК.",
                                      "Not found. Turn on LAN Control for the lamp in the Yeelight app and check that it is on the same network as this PC."),
            _ => "",
        };
        LampInfo.Visibility = LampInfo.Text == "" ? Visibility.Collapsed : Visibility.Visible;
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

    void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void OnClose(object sender, RoutedEventArgs e) => Close();
    void OnFolder(object sender, RoutedEventArgs e) => Process.Start("explorer.exe", $"\"{AppContext.BaseDirectory.TrimEnd('\\')}\"");
    void OnGitHub(object sender, RoutedEventArgs e) => Process.Start(new ProcessStartInfo(Repo) { UseShellExecute = true });
}
