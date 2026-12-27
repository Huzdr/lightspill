using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Zagrava;

/// Рядок налаштування: назва з поясненням ліворуч, елемент керування праворуч.
sealed class Row : ContentControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(Row));
    public static readonly DependencyProperty HintProperty = DependencyProperty.Register(nameof(Hint), typeof(string), typeof(Row));
    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Hint { get => (string)GetValue(HintProperty); set => SetValue(HintProperty, value); }

    public Row() => Focusable = false;

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        // щоб екранний диктор називав повзунок чи перемикач назвою рядка
        var target = Content is Panel p ? p.Children.OfType<Control>().FirstOrDefault() : Content as DependencyObject;
        if (target != null && AutomationProperties.GetName(target) == "") AutomationProperties.SetName(target, Title ?? "");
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
        dc.DrawRoundedRectangle(Hues, null, r, 6, 6);
        dc.DrawRoundedRectangle(White, null, r, 6, 6);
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

/// Живий вигляд: екран, ділянки захвату і діоди навколо з тим кольором, що зараз на стрічці.
sealed class Preview : Grid
{
    sealed class Layer(Action<DrawingContext> draw) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc) => draw(dc);
    }

    readonly Layer _glow, _sharp;
    readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    static readonly Brush ScreenBrush = Frozen(Color.FromRgb(0x0B, 0x0B, 0x0D));
    static readonly Pen ScreenPen = new(Frozen(Color.FromRgb(0x3A, 0x3A, 0x40)), 1);
    static readonly Brush Unlit = Frozen(Color.FromRgb(0x2C, 0x2C, 0x31));

    public Engine? Engine { get; set; }

    public Preview()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;
        Children.Add(_glow = new Layer(DrawGlow) { Effect = new BlurEffect { Radius = 60, RenderingBias = RenderingBias.Performance } });
        Children.Add(_sharp = new Layer(DrawSharp));
        _timer.Tick += (_, _) => { _glow.InvalidateVisual(); _sharp.InvalidateVisual(); };
        IsVisibleChanged += (_, _) => _timer.IsEnabled = IsVisible;
        Unloaded += (_, _) => _timer.Stop();
    }

    static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    Rect ScreenRect()
    {
        const double pad = 46;
        double h = Math.Max(10, ActualHeight - 2 * pad), w = Math.Min(h * 16 / 9, Math.Max(10, ActualWidth - 2 * pad));
        return new Rect((ActualWidth - w) / 2, pad, w, h);
    }

    static Point Led(Cell c, Rect s, double gap) => c.Side switch
    {
        Side.Left => new(s.Left - gap, s.Top + (c.Y0 + c.Y1) / 2 * s.Height),
        Side.Top => new(s.Left + (c.X0 + c.X1) / 2 * s.Width, s.Top - gap),
        Side.Right => new(s.Right + gap, s.Top + (c.Y0 + c.Y1) / 2 * s.Height),
        _ => new(s.Left + (c.X0 + c.X1) / 2 * s.Width, s.Bottom + gap),
    };

    static Color At(float[] v, int i, double alpha = 1) =>
        Color.FromArgb((byte)(255 * alpha), (byte)(255 * v[i * 3]), (byte)(255 * v[i * 3 + 1]), (byte)(255 * v[i * 3 + 2]));

    static float Peak(float[] v, int i) => Math.Max(v[i * 3], Math.Max(v[i * 3 + 1], v[i * 3 + 2]));

    void DrawGlow(DrawingContext dc)
    {
        if (Engine?.View is not { } v) return;
        var s = ScreenRect();
        for (int i = 0; i < v.Cells.Length; i++)
            if (Peak(v.Colors, i) > 0.02f)
                dc.DrawEllipse(Frozen(At(v.Colors, i, Math.Min(1, Peak(v.Colors, i) * 1.5) * (0.35 + 0.65 * v.Config.Brightness))), null, Led(v.Cells[i], s, 6), 20, 20);
    }

    void DrawSharp(DrawingContext dc)
    {
        var s = ScreenRect();
        dc.DrawRoundedRectangle(ScreenBrush, ScreenPen, s, 4, 4);
        if (Engine?.View is not { } v) return;
        for (int i = 0; i < v.Cells.Length; i++)
        {
            var c = v.Cells[i];
            bool lit = Peak(v.Colors, i) > 0.02f;
            // ділянка, з якої діод бере колір
            if (v.Config.Mode == LightMode.Screen && lit)
                dc.DrawRectangle(Frozen(At(v.Colors, i, 0.45)), null, new Rect(s.Left + c.X0 * s.Width, s.Top + c.Y0 * s.Height, (c.X1 - c.X0) * s.Width, (c.Y1 - c.Y0) * s.Height));
            var p = Led(c, s, 9);
            dc.DrawRoundedRectangle(lit ? Frozen(At(v.Colors, i)) : Unlit, null, new Rect(p.X - 2.5, p.Y - 2.5, 5, 5), 1.5, 1.5);
        }
        if (v.Cells.Length > 0)
        {
            var one = new FormattedText("1", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI Semibold"), 13, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            var p = Led(v.Cells[0], s, 24);
            dc.DrawText(one, new Point(p.X - one.Width / 2, p.Y - one.Height / 2));
        }
    }
}
