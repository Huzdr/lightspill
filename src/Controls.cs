using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Lightspill;

/// Повзунок на весь рядок: назва, значок і значення всередині, тягнути можна з будь-якого місця.
sealed class Bar : Slider
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(Bar));
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(string), typeof(Bar));
    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Icon { get => (string)GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public string Format { get; set; } = "{0}";

    FrameworkElement? _box, _fill;
    TextBlock? _value;

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        if (AutomationProperties.GetName(this) == "") AutomationProperties.SetName(this, Title ?? "");
        (SmallChange, LargeChange) = (TickFrequency, TickFrequency * 5); // стрілки та PageUp/PageDown
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _box = (FrameworkElement)GetTemplateChild("PART_Box");
        _fill = (FrameworkElement)GetTemplateChild("PART_Fill");
        _value = (TextBlock)GetTemplateChild("PART_Value");
        _box.SizeChanged += (_, e) => { _box.Clip = new RectangleGeometry(new Rect(e.NewSize), 14, 14); Show(); };
        Show();
    }

    protected override void OnValueChanged(double oldValue, double newValue) { base.OnValueChanged(oldValue, newValue); Show(); }

    void Show()
    {
        if (_box == null) return;
        _fill!.Width = _box.ActualWidth * (Value - Minimum) / (Maximum - Minimum);
        _value!.Text = string.Format(System.Globalization.CultureInfo.CurrentCulture, Format, Value);
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e) { Focus(); CaptureMouse(); Pull(e); e.Handled = true; }
    protected override void OnMouseMove(MouseEventArgs e) { if (IsMouseCaptured) Pull(e); }
    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    void Pull(MouseEventArgs e)
    {
        double v = Minimum + Math.Clamp(e.GetPosition(this).X / ActualWidth, 0, 1) * (Maximum - Minimum);
        SetCurrentValue(ValueProperty, Math.Clamp(Minimum + Math.Round((v - Minimum) / TickFrequency) * TickFrequency, Minimum, Maximum));
    }
}

/// Поле вибору кольору: відтінок по горизонталі, насиченість по вертикалі.
sealed class ColorField : FrameworkElement
{
    public static readonly DependencyProperty HexProperty = DependencyProperty.Register(nameof(Hex), typeof(string), typeof(ColorField),
        new FrameworkPropertyMetadata("#FFFFFF", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender));
    public string Hex { get => (string)GetValue(HexProperty); set => SetValue(HexProperty, value); }
    public event EventHandler? Picked;

    static readonly Brush Hues = new LinearGradientBrush(new GradientStopCollection(
        Enumerable.Range(0, 7).Select(i => new GradientStop(Rgb(i / 6.0 % 1, 1), i / 6.0))), 0);
    static readonly Brush White = new LinearGradientBrush(Color.FromArgb(0, 255, 255, 255), Colors.White, 90);

    public ColorField() { Cursor = Cursors.Cross; ClipToBounds = false; }

    static Color Rgb(double hue, double sat)
    {
        byte C(int k) => (byte)Math.Round(255 * (1 - sat * (1 - Effects.Hue(hue, k))));
        return Color.FromRgb(C(0), C(1), C(2));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var r = new Rect(RenderSize);
        dc.DrawRoundedRectangle(Hues, null, r, 14, 14);
        dc.DrawRoundedRectangle(White, null, r, 14, 14);
        Color c;
        try { c = (Color)ColorConverter.ConvertFromString(Hex); } catch (FormatException) { return; }
        var hsb = System.Drawing.Color.FromArgb(c.R, c.G, c.B);
        double max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B));
        double sat = max == 0 ? 0 : 1 - min / max;
        var p = new Point(hsb.GetHue() / 360 * r.Width, (1 - sat) * r.Height);
        dc.DrawEllipse(new SolidColorBrush(c), new Pen(Brushes.Black, 4), p, 9, 9);
        dc.DrawEllipse(null, new Pen(Brushes.White, 2), p, 9, 9);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { CaptureMouse(); Pick(e.GetPosition(this)); }
    protected override void OnMouseMove(MouseEventArgs e) { if (IsMouseCaptured) Pick(e.GetPosition(this)); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    void Pick(Point p)
    {
        var c = Rgb(Math.Clamp(p.X / ActualWidth, 0, 0.9999), 1 - Math.Clamp(p.Y / ActualHeight, 0, 1));
        Hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        Picked?.Invoke(this, EventArgs.Empty);
    }
}

/// Тло вікна: монітор із живою картинкою, діоди навколо і світло, яке вони зараз кидають на стіну.
sealed class Preview : FrameworkElement
{
    const int W = 120, H = 80;      // світло розмите, тому рахуємо його дрібно й розтягуємо
    const double Reach = 95;        // як далеко від стрічки розходиться світло
    static readonly Rect Monitor = new(0, 150, 340, 191);

    readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    readonly WriteableBitmap _wall = new(W, H, 96, 96, PixelFormats.Bgr32, null);
    readonly float[] _light = new float[W * H * 3];
    WriteableBitmap? _picture;
    static readonly Brush Bezel = Frozen(Color.FromRgb(0x08, 0x08, 0x0C)), Dark = Frozen(Color.FromRgb(0x12, 0x11, 0x18));
    static readonly Brush Unlit = Frozen(Color.FromRgb(0x33, 0x31, 0x3B));

    public Engine? Engine { get; set; }
    public bool ShowZones { get; set; } // ділянки, з яких діоди беруть колір
    public bool ShowFirst { get; set; } // де перший діод

    public Preview()
    {
        IsHitTestVisible = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
        _timer.Tick += (_, _) => { if (Window.GetWindow(this)?.WindowState != WindowState.Minimized) InvalidateVisual(); }; // згорнуте вікно не малюємо
        IsVisibleChanged += (_, _) => _timer.IsEnabled = IsVisible;
        Unloaded += (_, _) => _timer.Stop();
    }

    static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    static Point Led(Cell c, Rect s, double gap) => c.Side switch
    {
        Side.Left => new(s.Left - gap, s.Top + (c.Y0 + c.Y1) / 2 * s.Height),
        Side.Top => new(s.Left + (c.X0 + c.X1) / 2 * s.Width, s.Top - gap),
        Side.Right => new(s.Right + gap, s.Top + (c.Y0 + c.Y1) / 2 * s.Height),
        _ => new(s.Left + (c.X0 + c.X1) / 2 * s.Width, s.Bottom + gap),
    };

    static Color At(float[] v, int i, float white = 0)
    {
        byte C(int c) => (byte)(255 * (v[i * 3 + c] + (1 - v[i * 3 + c]) * white));
        return Color.FromRgb(C(0), C(1), C(2));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var s = Monitor;
        s.X = (ActualWidth - s.Width) / 2;
        var v = Engine?.View;
        if (v != null) { Shine(v, s); dc.DrawImage(_wall, new Rect(RenderSize)); }

        var outer = s;
        outer.Inflate(5, 5);
        dc.DrawRoundedRectangle(Bezel, null, outer, 12, 12);
        if (Engine?.Picture is { } p) { Copy(p); dc.PushClip(new RectangleGeometry(s, 8, 8)); dc.DrawImage(_picture, s); dc.Pop(); }
        else dc.DrawRoundedRectangle(Dark, null, s, 8, 8);
        if (v == null) return;

        for (int i = 0; i < v.Cells.Length; i++)
        {
            var c = v.Cells[i];
            bool lit = Math.Max(v.Colors[i * 3], Math.Max(v.Colors[i * 3 + 1], v.Colors[i * 3 + 2])) > 0.02f;
            if (ShowZones) dc.DrawRectangle(Frozen(At(v.Colors, i)), new Pen(Bezel, 1), new Rect(s.Left + c.X0 * s.Width, s.Top + c.Y0 * s.Height, (c.X1 - c.X0) * s.Width, (c.Y1 - c.Y0) * s.Height));
            var at = Led(c, s, 11);
            dc.DrawRoundedRectangle(lit ? Frozen(At(v.Colors, i, 0.4f)) : Unlit, null, new Rect(at.X - 2.5, at.Y - 2.5, 5, 5), 1.5, 1.5);
        }
        if (ShowFirst && v.Cells.Length > 0)
        {
            var one = new FormattedText("1", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI Semibold"), 14, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            var at = Led(v.Cells[0], s, 28);
            dc.DrawText(one, new Point(at.X - one.Width / 2, at.Y - one.Height / 2));
        }
    }

    static float Bell(double d) => (float)Math.Exp(-d * d / (2 * Reach * Reach));

    /// Кожна сторона стрічки — пряма, тому її світло рахуємо окремо вздовж і впоперек, а не для кожної пари піксель-діод.
    void Shine(Engine.Snapshot v, Rect s)
    {
        Array.Clear(_light);
        double sx = ActualWidth / W, sy = ActualHeight / H;
        foreach (var side in v.Cells.Select((c, i) => (Cell: c, Index: i)).GroupBy(x => x.Cell.Side))
        {
            bool vertical = side.Key is Side.Left or Side.Right;
            int n = vertical ? H : W;
            double step = vertical ? sy : sx, share = (vertical ? s.Height : s.Width) / side.Count() / (Reach * Math.Sqrt(2 * Math.PI));
            var along = new float[n * 3];
            foreach (var (cell, i) in side)
            {
                var p = Led(cell, s, 0);
                for (int k = 0; k < n; k++)
                {
                    float w = Bell((k + 0.5) * step - (vertical ? p.Y : p.X)) * (float)share;
                    for (int c = 0; c < 3; c++) along[k * 3 + c] += w * v.Colors[i * 3 + c];
                }
            }
            var line = Led(side.First().Cell, s, 0);
            var across = Enumerable.Range(0, vertical ? W : H).Select(k => Bell((k + 0.5) * (vertical ? sx : sy) - (vertical ? line.X : line.Y))).ToArray();
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                    for (int c = 0; c < 3; c++)
                        _light[(y * W + x) * 3 + c] += vertical ? across[x] * along[y * 3 + c] : across[y] * along[x * 3 + c];
        }
        float power = 0.35f + 0.55f * v.Config.Brightness;
        var px = new int[W * H];
        for (int i = 0; i < px.Length; i++)
            px[i] = Pack(0.051f + power * _light[i * 3], 0.051f + power * _light[i * 3 + 1], 0.075f + power * _light[i * 3 + 2]);
        _wall.WritePixels(new Int32Rect(0, 0, W, H), px, W * 4, 0);
    }

    static int Pack(float r, float g, float b) => (int)(255 * Math.Min(r, 1)) << 16 | (int)(255 * Math.Min(g, 1)) << 8 | (int)(255 * Math.Min(b, 1));

    void Copy(Frame p)
    {
        if (_picture == null || _picture.PixelWidth != p.Width || _picture.PixelHeight != p.Height) _picture = new(p.Width, p.Height, 96, 96, PixelFormats.Bgr32, null);
        var px = new int[p.Width * p.Height];
        for (int i = 0; i < px.Length; i++) px[i] = Pack(p.Rgb[i * 3], p.Rgb[i * 3 + 1], p.Rgb[i * 3 + 2]);
        _picture.WritePixels(new Int32Rect(0, 0, p.Width, p.Height), px, p.Width * 4, 0);
    }
}
