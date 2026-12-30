using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Lightspill;

/// Несправжня лампа на 127.0.0.1: приймає ті самі команди, що й Screen Light Bar Pro, а збої робить на вимогу.
sealed class FakeLamp : IDisposable
{
    readonly TcpListener _tcp = new(IPAddress.Loopback, Lamp.TcpPort);
    readonly UdpClient _udp = new(new IPEndPoint(IPAddress.Loopback, Lamp.UdpPort));
    public readonly string[] State = ["on", "50", "1", "13395711", "4000", "280", "60", "off", "100", "3338"];
    public volatile string Token = "";
    public volatile int Sessions, Lose, Slow, Gap; // Lose — скільки команд переднього світла загубити, Slow — затримка відповіді, Gap — найдовша пауза між кадрами, мс
    long _frame;

    public FakeLamp()
    {
        _tcp.Start();
        Serve(() => { var c = _tcp.AcceptTcpClient(); Serve(Answer(c)); });
        Serve(Receive);
    }

    static void Serve(Action step) => new Thread(() =>
    {
        try { while (true) step(); }
        catch (Exception e) when (e is SocketException or IOException or ObjectDisposedException or InvalidOperationException) { }
    }) { IsBackground = true }.Start();

    Action Answer(TcpClient c)
    {
        var r = new StreamReader(c.GetStream());
        return () =>
        {
            using var j = JsonDocument.Parse(r.ReadLine() ?? throw new IOException());
            Thread.Sleep(Slow);
            string state = string.Join(',', State.Select(s => $"\"{s}\""));
            c.GetStream().Write(Encoding.ASCII.GetBytes($"{{\"id\":{j.RootElement.GetProperty("id")},\"result\":[{state}]}}\r\n"));
        };
    }

    void Receive()
    {
        IPEndPoint? from = null;
        using var j = JsonDocument.Parse(_udp.Receive(ref from));
        void Reply(string s) => _udp.Send(Encoding.ASCII.GetBytes(s + "\r\n"), from!);
        var p = j.RootElement.GetProperty("params");
        string method = j.RootElement.GetProperty("method").GetString()!;
        if (method == "udp_sess_new")
        {
            Token = Guid.NewGuid().ToString("N");
            Sessions++;
            Reply($"{{\"id\":1, \"method\":\"udp_sess_token\", \"params\":{{\"token\":\"{Token}\"}}}}");
        }
        else if (j.RootElement.GetProperty("token").GetString() != Token) Reply("{\"id\":1, \"error\":{\"code\":-1, \"message\":\"invalid parameter\"}}");
        else if (method == "udp_sess_keep_alive") Reply($"{{\"id\":1, \"result\":[\"ok\"], \"token\":\"{Token}\"}}");
        else if (method == "bg_set_power") State[0] = p[0].GetString()!;
        else if (method.StartsWith("set_") && Lose > 0) Lose--;
        else if (method == "set_power") State[7] = p[0].GetString()!;
        else if (method == "set_bright" && State[7] == "on") State[8] = p[0].ToString();
        else if (method == "set_ct_abx" && State[7] == "on") State[9] = p[0].ToString();
        else if (method == "bg_set_scene")
        {
            Gap = Math.Max(Gap, (int)(Environment.TickCount64 - _frame));
            _frame = Environment.TickCount64;
            State[0] = p[2].GetInt32() == 0 ? "off" : "on";
            if (State[0] == "on") (State[1], State[2], State[3]) = (p[2].ToString(), "1", p[1].ToString());
        }
    }

    public void Dispose() { _tcp.Dispose(); _udp.Dispose(); }

    /// Увесь шлях лампи: підключення, збої, повернення попереднього вигляду.
    public static List<(bool Ok, string Name)> Run()
    {
        var res = new List<(bool, string)>();
        var cfg = new Config { Port = "COM_NONE", Mode = LightMode.Static, Color = "#FF0000", SmoothingMs = 0, Lamp = true };
        var eng = new Engine(cfg.Snapshot());
        eng.Start();
        using var fake = new FakeLamp();
        var lamp = new Lamp(eng) { Search = () => (IPAddress.Loopback, "") };
        lamp.Start();
        bool Until(int ms, Func<bool> done)
        {
            for (var end = Environment.TickCount64 + ms; Environment.TickCount64 < end; Thread.Sleep(20)) if (done()) return true;
            return false;
        }
        bool Look(string look) => string.Join(' ', fake.State[..4]) == look;
        void Check(string name, bool ok) => res.Add((ok, name + (ok ? "" : ": " + string.Join(' ', fake.State) + $", сесій {fake.Sessions}, {lamp.State}")));

        Check("лампа підключається і бере колір", Until(3000, () => Look("on 100 1 16711680") && lamp.State == LampState.Running));
        fake.Token = "забуто"; lamp.SetFront(true);
        Check("натискання під час втрати сесії не губиться", Until(7000, () => fake.State[7] == "on" && fake.Sessions == 2));
        Thread.Sleep(2500);
        fake.Lose = 1; lamp.SetFront(false);
        Check("загублена команда повторюється", Until(4000, () => fake.State[7] == "off") && !lamp.Front);
        fake.State[7] = "on"; fake.State[8] = "70"; fake.State[9] = "5000"; fake.Slow = 1200; fake.Gap = 0;
        Check("переднє світло, ввімкнене пультом, видно у вікні, навіть коли лампа повільна", Until(8000, () => lamp is { Front: true, FrontBright: 70, FrontKelvin: 5000 }));
        Check($"повільна відповідь не спиняє кольори (пауза {fake.Gap} мс)", fake.Gap is > 0 and < 800);
        fake.Slow = 0;
        for (int i = 60; i >= 40; i--) { lamp.SetFrontBright(i); Thread.Sleep(10); }
        lamp.SetFrontKelvin(2700);
        Check("яскравість і температура переднього світла", Until(1000, () => fake.State[8] == "40" && fake.State[9] == "2700"));
        fake.Lose = 1; lamp.SetFrontBright(25);
        Check("загублена яскравість повторюється", Until(4000, () => fake.State[8] == "25") && fake.State[9] == "2700" && lamp.FrontBright == 25);
        cfg.LampBack = LampBack.Own; eng.Config = cfg.Snapshot();
        bool restored = Until(2000, () => Look("on 50 1 13395711"));
        lamp.SetFront(false);
        Check("«без змін»: задня підсвітка своя, а переднє світло перемикається", restored && Until(1000, () => fake.State[7] == "off"));
        lamp.SetFront(true);
        Until(1000, () => fake.State[7] == "on");
        cfg.LampBack = LampBack.Color; cfg.LampColor = "#0000FF"; cfg.LampBrightness = 0.4f; eng.Config = cfg.Snapshot();
        Check("окремий колір", Until(1000, () => Look("on 40 1 255")));
        cfg.Enabled = false; eng.Config = cfg.Snapshot();
        Check("загальний вимикач гасить і окремий колір", Until(1000, () => fake.State[0] == "off"));
        cfg.Enabled = true; cfg.LampBack = LampBack.Strip; cfg.LampBrightness = 1; eng.Config = cfg.Snapshot();
        Check("знову як стрічка", Until(1000, () => Look("on 100 1 16711680")) && fake.State[7] == "on");
        cfg.Lamp = false; eng.Config = cfg.Snapshot();
        Check("після вимкнення лампа світить, як раніше", Until(2000, () => Look("on 50 1 13395711")) && Until(1000, () => lamp.State == LampState.Off));
        cfg.Lamp = true; eng.Config = cfg.Snapshot();
        Until(3000, () => Look("on 100 1 16711680"));
        lamp.Dark = true;
        Check("ПК засинає: лампа гасне", Until(1000, () => fake.State[0] == "off"));
        lamp.Stop(); lamp.Join();
        Check("ПК вимикається: лампа темна і пам'ятає свій колір", Look("off 50 1 13395711") && fake.State[7] == "on");
        eng.Stop();
        return res;
    }
}
