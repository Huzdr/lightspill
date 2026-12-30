namespace Lightspill;

sealed record Frame(int Width, int Height, float[] Rgb);

/// Ділянка екрана під одним діодом, у частках екрана.
readonly record struct Cell(Side Side, float X0, float Y0, float X1, float Y1);

enum Side { Left, Top, Right, Bottom } // за годинниковою стрілкою від нижнього лівого кута

static class Leds
{
    /// Ділянки в порядку діодів на стрічці.
    public static Cell[] Layout(Config c)
    {
        int[] counts = [c.Left, c.Top, c.Right, c.Bottom];
        var sides = new List<Cell>[4];
        for (int s = 0; s < 4; s++)
        {
            sides[s] = [];
            for (int i = 0; i < counts[s]; i++)
            {
                float a = (float)i / counts[s], b = (i + 1f) / counts[s], d = c.Depth;
                sides[s].Add((Side)s switch
                {
                    Side.Left => new(Side.Left, 0, 1 - b, d, 1 - a),
                    Side.Top => new(Side.Top, a, 0, b, d),
                    Side.Right => new(Side.Right, 1 - d, a, 1, b),
                    _ => new(Side.Bottom, 1 - b, 1 - d, 1 - a, 1),
                });
            }
        }
        var all = new List<Cell>();
        for (int k = 0; k < 4; k++)
            all.AddRange(c.Reverse ? Enumerable.Reverse(sides[((int)c.Start + 3 - k) % 4]) : sides[((int)c.Start + k) % 4]);

        int n = all.Count;
        return Enumerable.Range(0, n).Select(i => all[((i + c.Offset) % n + n) % n]).ToArray();
    }

    /// Середній колір (0..1) під кожним діодом. inset — чорні смуги фільму.
    public static float[] Zones(Frame f, Cell[] cells, float insetX = 0, float insetY = 0)
    {
        var res = new float[cells.Length * 3];
        for (int i = 0; i < cells.Length; i++)
        {
            var z = cells[i];
            int x0 = Px(z.X0, insetX, f.Width), x1 = Math.Clamp(Px(z.X1, insetX, f.Width), x0 + 1, f.Width);
            int y0 = Px(z.Y0, insetY, f.Height), y1 = Math.Clamp(Px(z.Y1, insetY, f.Height), y0 + 1, f.Height);
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                    for (int k = 0; k < 3; k++) res[i * 3 + k] += f.Rgb[(y * f.Width + x) * 3 + k];
            for (int k = 0; k < 3; k++) res[i * 3 + k] /= (x1 - x0) * (y1 - y0);
        }
        return res;
    }

    /// Робить тьмяні кольори екрана яскравішими. Відтінок не міняється, чорне лишається чорним, біле білим.
    public static float[] Lift(float[] rgb, Config c)
    {
        var res = new float[rgb.Length];
        for (int i = 0; i < rgb.Length; i += 3)
        {
            float light = MathF.Pow(Math.Max(rgb[i], Math.Max(rgb[i + 1], rgb[i + 2])), c.Gamma);
            float gain = MathF.Pow(c.Boost / (1 + (c.Boost - 1) * light), 1 / c.Gamma); // Packet ще піднесе до гами
            for (int k = i; k < i + 3; k++) res[k] = rgb[k] * gain;
        }
        return res;
    }

    static int Px(float v, float inset, int size) => (int)((inset + v * (1 - 2 * inset)) * size);

    /// Перевірка стрічки: перший діод білий, ліво червоне, верх зелений, право синє, низ жовтий.
    public static float[] TestPattern(Cell[] cells)
    {
        var rgb = new float[cells.Length * 3];
        for (int i = 0; i < cells.Length; i++)
        {
            (float r, float g, float b) = i == 0 ? (1, 1, 1) : cells[i].Side switch
            {
                Side.Left => (1f, 0f, 0f),
                Side.Top => (0, 1, 0),
                Side.Right => (0, 0, 1),
                _ => (1, 0.7f, 0),
            };
            rgb[i * 3] = r; rgb[i * 3 + 1] = g; rgb[i * 3 + 2] = b;
        }
        return rgb;
    }

    /// Середній колір діодів посередині верху, біля лампи. Без верхньої сторони — усієї стрічки.
    public static float[] TopMiddle(float[] rgb, Cell[] cells)
    {
        var near = Enumerable.Range(0, cells.Length).Where(i => cells[i] is { Side: Side.Top, X0: < 0.66f, X1: > 0.34f }).ToArray();
        if (near.Length == 0) near = Enumerable.Range(0, cells.Length).ToArray();
        return [.. Enumerable.Range(0, 3).Select(k => near.Select(i => rgb[i * 3 + k]).DefaultIfEmpty().Average())];
    }

    /// Пакет Adalight: "Ada", кількість-1, контрольна сума, кольори.
    public static byte[] Packet(float[] rgb, Config c)
    {
        int n = rgb.Length / 3;
        var p = new byte[6 + rgb.Length];
        p[0] = (byte)'A'; p[1] = (byte)'d'; p[2] = (byte)'a';
        p[3] = (byte)((n - 1) >> 8); p[4] = (byte)(n - 1); p[5] = (byte)(p[3] ^ p[4] ^ 0x55);
        for (int i = 0; i < n; i++)
            for (int k = 0; k < 3; k++)
            {
                float v = rgb[i * 3 + "RGB".IndexOf(c.ColorOrder[k])];
                p[6 + i * 3 + k] = (byte)MathF.Round(255 * Math.Clamp(MathF.Pow(v, c.Gamma) * c.Brightness, 0, 1));
            }
        return p;
    }

    /// Скільки кадрів на секунду реально пролазить у порт, із запасом 20 %.
    public static double MaxFps(Config c) => 0.8 * c.Baud / 10 / (6 + 3 * Math.Max(1, c.Count));
}
