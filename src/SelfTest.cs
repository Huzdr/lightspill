using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace Lightspill;

/// Lightspill.exe --selftest: розкладка, пакет, збереження і живий захват повноекранного вікна.
/// Результат у selftest.txt поруч з exe, код виходу 0 — усе добре. Порт і справжні налаштування не чіпає.
static class SelfTest
{
    static readonly Color[] SideColors = [Color.Red, Color.Lime, Color.Blue, Color.Yellow];

    public static int Run()
    {
        var log = new List<string>();
        bool ok = true;
        void Check(bool c, string name) { ok &= c; log.Add((c ? "OK   " : "FAIL ") + name); }
        static Config Strip(int l, int t, int r, int b) => new() { Left = l, Top = t, Right = r, Bottom = b, Gamma = 1, Port = "COM_NONE" };
        static string Order(Config c) => string.Concat(Leds.Layout(c).Select(x => x.Side.ToString()[0]));

        Check(Order(Strip(1, 2, 1, 2)) == "LTTRBB", "порядок: знизу зліва за годинником");
        var o = Strip(1, 2, 1, 2); o.Reverse = true; o.Start = Corner.BottomRight;
        Check(Order(o) == "RTTLBB", "порядок: знизу справа проти годинника");
        o.Start = Corner.TopLeft; o.Reverse = false;
        Check(Order(o) == "TTRBBL", "порядок: зверху зліва за годинником");
        o.Offset = -1;
        Check(Order(o) == "LTTRBB", "зсув першого діода");
        o = Strip(20, 21, 19, 0); o.Reverse = true; // так збережено у версії без нижньої сторони
        var old = Leds.Layout(o);
        Check(old[0] is { Side: Side.Right, Y1: 1 } && old[59] is { Side: Side.Left, Y1: 1 } && old[19].Side == Side.Top, "старі налаштування дають той самий порядок");
        Check(Leds.Layout(Strip(0, 0, 0, 0)).Length == 0 && Order(Strip(0, 3, 0, 0)) == "TTT", "сторони без діодів");

        var p = Leds.Packet(Leds.TestPattern(old), o);
        Check(p.Length == 186 && p[0] == 'A' && p[1] == 'd' && p[2] == 'a' && p[3] == 0 && p[4] == 59 && p[5] == (59 ^ 0x55), "заголовок пакета");
        Check(p[6..12].SequenceEqual(new byte[] { 255, 255, 255, 0, 0, 255 }) && p[^3] == 255 && p[^2] == 0, "кольори перевірки стрічки");
        var grb = Leds.Packet([1, 0, 0], new Config { ColorOrder = "GRB" });
        Check(grb[6] == 0 && grb[7] == 255, "порядок GRB");
        Check(Leds.MaxFps(Strip(75, 75, 75, 75)) is > 10 and < 11, "300 діодів на 115200 не переповнюють порт");

        var dim = new Config { Boost = 25 };
        byte[] Lifted(float r, float g, float b) => Leds.Packet(Leds.Lift([r, g, b], dim), dim)[6..];
        Check(Lifted(0, 0, 0) is [0, 0, 0] && Lifted(1, 1, 1) is [255, 255, 255] && Lifted(0.02f, 0.02f, 0.02f)[0] <= 2, "підсилення не чіпає чорне й біле");
        var warm = Lifted(0.2f, 0.1f, 0);
        Check(warm[0] is > 100 and < 118 && Math.Abs((float)warm[1] / warm[0] - 0.218f) < 0.01f && warm[2] == 0, "підсилення піднімає темний колір і зберігає відтінок");
        dim.Boost = 1;
        Check(Lifted(0.4f, 0.2f, 0.1f).SequenceEqual(Leds.Packet([0.4f, 0.2f, 0.1f], dim)[6..]), "підсилення ×1 нічого не міняє");

        var fx = new Config { Left = 20, Top = 20, Right = 20, Color = "#FF8000", Mode = LightMode.Static };
        var st = Effects.Render(fx, 3);
        Check(st.Length == 180 && st[177] == 1 && Math.Abs(st[178] - 0.502f) < 0.01f && st[179] == 0, "статичний колір");
        fx.Mode = LightMode.Breathing;
        Check(Leds.Packet(Effects.Render(fx, 0), fx)[6] is > 5 and < 20 && Effects.Render(fx, 2.5)[0] > 0.99f, "дихання");
        fx.Mode = LightMode.Rainbow;
        var rb = Effects.Render(fx, 0);
        Check(rb[0] == 1 && rb[1] == 0 && rb[2] == 0 && rb[20 * 3 + 1] == 1 && rb[20 * 3] < 0.01f && rb[40 * 3 + 2] == 1 && rb[40 * 3 + 1] < 0.01f, "веселка");

        // --- лампа (лише розрахунки, справжню не чіпаємо) ---
        var lc = new Config { Left = 20, Top = 21, Right = 19, Gamma = 1 };
        var lamp = Leds.Layout(lc);
        (int Rgb, int Bright) Lit(float r, float g, float b, int was = 50) =>
            Lamp.Frame([r, g, b], lc, (0x123456, was));
        var green = Leds.TopMiddle(Leds.TestPattern(lamp), lamp);
        Check(green is [0, 1, 0], "лампа бере колір середини верху");
        var sides = Leds.Layout(Strip(1, 0, 1, 0));
        Check(Leds.TopMiddle([1, 0, 0, 0, 0, 1], sides) is [0.5f, 0, 0.5f] && Leds.TopMiddle([], []) is [0, 0, 0], "лампа без верхньої сторони");
        Check(Lit(1, 0.5f, 0) == (0xFF8000, 100) && Lit(0.2f, 0.1f, 0) == (0xFF8000, 20), "темний колір лампи йде в яскравість");
        Check(Lit(0, 0, 0) == (0x123456, 0) && Lit(0.007f, 0, 0).Bright == 1 && Lit(0.007f, 0, 0, 0).Bright == 0, "лампа гасне на чорному і не блимає на межі");
        lc.Brightness = 0.5f; lc.LampBrightness = 0.5f;
        Check(Lit(1, 1, 1) == (0xFFFFFF, 25), "яскравість лампи");
        lc.LampBack = LampBack.Color;
        Check(Lit(1, 1, 1) == (0xFFFFFF, 50), "окремий колір лампи не залежить від яскравості стрічки");
        Check(Lamp.Suits("HTTP/1.1 200 OK\r\nmodel: lamp15\r\nsupport: get_prop bg_set_scene udp_sess_new\r\npower: on\r\n")
            && !Lamp.Suits("HTTP/1.1 200 OK\r\nmodel: color\r\nsupport: get_prop set_scene udp_sess_new\r\n"), "пошук підходящої лампи");
        Check(Lamp.Guess("HTTP/1.1 200 OK\r\npower: on\r\nbright: 100\r\nrgb: 13395711\r\n") is ["on", "50", "1", "13395711", ..], "колір лампи з відповіді на пошук");
        using (var cmd = System.Text.Json.JsonDocument.Parse(Lamp.Command("bg_set_scene", "\"color\",255,40,0,\"sudden\"", "ab12")))
            Check(cmd.RootElement.GetProperty("params")[1].GetInt32() == 255 && cmd.RootElement.GetProperty("token").GetString() == "ab12", "команда лампі");

        string real = Config.FilePath;
        Config.FilePath = Path.Combine(Path.GetTempPath(), $"lightspill-selftest-{Environment.ProcessId}.json");
        try
        {
            new Config { Mode = LightMode.Breathing, Color = "#123456", Speed = 0.25f, Boost = 40, Start = Corner.TopRight, Left = 7, Lamp = true, LampBack = LampBack.Color, LampColor = "#0000FF", LampBrightness = 0.4f }.Save();
            var back = Config.Load();
            Check(back is { Mode: LightMode.Breathing, Color: "#123456", Speed: 0.25f, Boost: 40, Start: Corner.TopRight, Left: 7, Lamp: true, LampBack: LampBack.Color, LampColor: "#0000FF", LampBrightness: 0.4f }, "налаштування зберігаються");
            File.WriteAllText(Config.FilePath, """{ "Left": -5, "Fps": 0, "Color": "зелений", "ColorOrder": "XYZ", "Port": null }""");
            back = Config.Load();
            Check(back is { Left: 0, Fps: 5, Color: "#FF8C28", ColorOrder: "RGB", Port: "" }, "неправильні значення виправляються");
        }
        finally { File.Delete(Config.FilePath); Config.FilePath = real; }

        var lampRun = Task.Run(FakeLamp.Run); // іде паралельно із захватом

        // --- живий захват ---
        var cfg = Strip(20, 21, 19, 0);
        cfg.SmoothingMs = 0;
        float barX = 0, barY = 0;
        var eng = new Engine(cfg.Snapshot());
        eng.Start();
        using var form = new Form { FormBorderStyle = FormBorderStyle.None, TopMost = true, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Bounds = Screen.PrimaryScreen!.Bounds };
        form.Paint += (_, e) =>
        {
            int ox = (int)(form.ClientSize.Width * barX), oy = (int)(form.ClientSize.Height * barY);
            int w = form.ClientSize.Width - 2 * ox, h = form.ClientSize.Height - 2 * oy, dx = w / 12, dy = h / 12;
            e.Graphics.Clear(Color.Black);
            e.Graphics.TranslateTransform(ox, oy);
            e.Graphics.FillRectangle(Brushes.Lime, 0, 0, w, dy);
            e.Graphics.FillRectangle(Brushes.Yellow, 0, h - dy, w, dy);
            e.Graphics.FillRectangle(Brushes.Red, 0, dy, dx, h - 2 * dy);
            e.Graphics.FillRectangle(Brushes.Blue, w - dx, dy, dx, h - 2 * dy);
        };
        form.Show();
        log.Add($"INFO вікно {form.ClientSize.Width}x{form.ClientSize.Height}");

        void Verify(string name)
        {
            eng.Config = cfg.Snapshot();
            form.Invalidate();
            Pump(1800);
            var z = eng.LastZones;
            var cells = Leds.Layout(cfg);
            var bad = new List<int>();
            for (int i = 0; i < cells.Length && z?.Length == cells.Length * 3; i++)
            {
                var c = cells[i];
                float mid = c.Side is Side.Left or Side.Right ? (c.Y0 + c.Y1) / 2 : (c.X0 + c.X1) / 2;
                if (mid is < 0.12f or > 0.88f) continue; // у кутах сходяться дві сторони
                var want = SideColors[(int)c.Side];
                if (Math.Abs(z[i * 3] - want.R / 255f) > 0.3 || Math.Abs(z[i * 3 + 1] - want.G / 255f) > 0.3 || Math.Abs(z[i * 3 + 2] - want.B / 255f) > 0.3) bad.Add(i);
            }
            Check(z?.Length == cells.Length * 3 && bad.Count == 0, $"{name}: неправильних зон {bad.Count} з {cells.Length}" + (bad.Count > 0 ? $" ({string.Join(' ', bad)})" : ""));
        }

        Verify("повний екран");
        eng.LastZones = null; eng.ForceLost = true;
        Pump(300);
        Verify("після втрати захвату");
        Check(eng.Captures == 2, "захват перестворено");
        cfg.Reverse = true; cfg.Start = Corner.BottomRight;
        Verify("проти годинника");
        cfg.Bottom = 25; cfg.Left = 0;
        Verify("інша кількість діодів на льоту, 3 сторони з низом");
        cfg.Left = 30; cfg.Right = 30; cfg.Top = 60; cfg.Bottom = 60;
        Verify("4 сторони, 180 діодів");
        barY = 0.128f;
        Verify("фільм 2.39:1, смуги зверху і знизу");
        barY = 0; barX = 0.125f;
        Verify("відео 4:3, смуги з боків");
        barX = 0;
        Verify("знову без смуг");
        form.Close();
        eng.Stop();
        foreach (var (good, name) in lampRun.GetAwaiter().GetResult()) Check(good, name);

        File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "selftest.txt"), log);
        return ok ? 0 : 1;
    }

    static void Pump(int ms)
    {
        var end = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < end) { Application.DoEvents(); Thread.Sleep(10); }
    }
}
