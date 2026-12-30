namespace Lightspill;

static class Effects
{
    /// Кольори (0..1) для режимів, що не залежать від екрана. phase — секунди з урахуванням швидкості.
    public static float[] Render(Config c, double phase)
    {
        int col = Convert.ToInt32(c.Color[1..], 16);
        // дихання: 5 с на цикл; мінімум 25 % до гами, інакше після неї стрічка гасне зовсім
        float level = c.Mode == LightMode.Breathing ? 0.625f - 0.375f * (float)Math.Cos(phase * 2 * Math.PI / 5) : 1;
        var rgb = new float[c.Count * 3];
        for (int i = 0; i < c.Count; i++)
            for (int k = 0; k < 3; k++)
                rgb[i * 3 + k] = c.Mode == LightMode.Rainbow
                    ? Hue((double)i / c.Count + phase / 10, k) // оберт за 10 с
                    : ((col >> (16 - 8 * k)) & 255) / 255f * level;
        return rgb;
    }

    /// Канал k (0=R, 1=G, 2=B) чистого відтінку hue, де 1 — повне коло.
    public static float Hue(double hue, int k) =>
        (float)Math.Clamp(Math.Abs((hue % 1 * 6 + (6 - 2 * k)) % 6 - 3) - 1, 0, 1);
}
