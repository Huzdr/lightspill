namespace Lightspill;

/// Шукає чорні смуги фільму, щоб зони брали колір з картинки, а не зі смуг.
sealed class BlackBars
{
    const float Dark = 0.04f, MaxInset = 0.25f;
    const double StableSec = 1;
    (int X, int Y) _seen;
    double _since;

    /// Частка екрана під смугою з кожного боку.
    public float X { get; private set; }
    public float Y { get; private set; }
    /// Той самий кадр уже нічого не змінить.
    public bool Settled { get; private set; }

    public void Update(Frame f, double now)
    {
        // менша зі смуг двох боків: субтитри на нижній смузі не заважають
        int y = Math.Min(Run(f.Height, i => RowDark(f, i)), Run(f.Height, i => RowDark(f, f.Height - 1 - i)));
        int x = Math.Min(Run(f.Width, i => ColDark(f, i)), Run(f.Width, i => ColDark(f, f.Width - 1 - i)));
        if (y > f.Height * MaxInset || x > f.Width * MaxInset) { _since = now; Settled = true; return; } // темна сцена: лишаємо як було
        if (_seen != (x, y)) { _seen = (x, y); _since = now; }
        Settled = now - _since >= StableSec;
        if (Settled) { X = Edge(x) / f.Width; Y = Edge(y) / f.Height; }
    }

    // +1: рядок на межі після зменшення картинки наполовину чорний
    static float Edge(int n) => n == 0 ? 0 : n + 1;
    static int Run(int n, Func<int, bool> dark) { int i = 0; while (i < n && dark(i)) i++; return i; }
    static bool RowDark(Frame f, int y) { for (int i = y * f.Width * 3; i < (y + 1) * f.Width * 3; i++) if (f.Rgb[i] > Dark) return false; return true; }
    static bool ColDark(Frame f, int x) { for (int y = 0; y < f.Height; y++) for (int k = 0; k < 3; k++) if (f.Rgb[(y * f.Width + x) * 3 + k] > Dark) return false; return true; }
}
