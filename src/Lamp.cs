using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lightspill;

enum LampState { Off, Searching, NotFound, Running }

/// Задня підсвітка лампи Yeelight світить разом із серединою верху стрічки або своїм кольором. Для переднього світла є вмикач, яскравість і температура.
/// Кольори йдуть через сесію UDP, бо TCP у Yeelight приймає лише близько 60 команд на хвилину.
/// shortcut: береться перша знайдена лампа, вибір додати, коли в когось їх буде дві.
sealed class Lamp(Engine engine)
{
    public const int TcpPort = 55443, UdpPort = 55444;
    public Func<(IPAddress Ip, string Reply)?>? Search; // лише для самоперевірки

    public volatile LampState State;
    public volatile bool Dark; // ПК засинає або вимикається

    public volatile bool Front; // чи світить переднє світло; пульт теж його перемикає, тому стан час від часу читаємо
    int _frontAsk;              // 1 увімкнути, -1 вимкнути, 0 нічого; ±2 — повторна спроба
    int _frontRetry;            // що повторити, якщо лампа не послухалась
    long _frontSet;

    // як Front, читаємо з лампи; вона приймає 1..100 % і 2700..6500 K, і лише коли переднє світло горить
    public volatile int FrontBright = 100, FrontKelvin = 4000;
    int _brightAsk, _kelvinAsk; // 0 нічого
    int _lookRetry;             // 1 — звірити й, якщо команда загубилась, надіслати ще раз

    volatile bool _stop;
    Thread? _thread;
    readonly Link _link = new();
    string[]? _before; // як світила лампа до нас: power, bright, lmode, rgb, ct, hue, sat, main_power, далі bright і ct переднього світла

    public void Start() { _thread = new Thread(Run) { IsBackground = true }; _thread.Start(); }
    public void Stop() => _stop = true;
    public void Join() => _thread?.Join(3000);

    public void SetFront(bool on)
    {
        Front = on;
        Interlocked.Exchange(ref _frontSet, Environment.TickCount64);
        Interlocked.Exchange(ref _frontAsk, on ? 1 : -1);
    }

    public void SetFrontBright(int percent) { FrontBright = percent; AskLook(ref _brightAsk, percent); }
    public void SetFrontKelvin(int kelvin) { FrontKelvin = kelvin; AskLook(ref _kelvinAsk, kelvin); }

    void AskLook(ref int ask, int value)
    {
        Interlocked.Exchange(ref _frontSet, Environment.TickCount64);
        Interlocked.Exchange(ref _lookRetry, 1);
        Interlocked.Exchange(ref ask, value);
    }

    void ShowLook(string[] state)
    {
        if (int.TryParse(state[8], out int bright)) FrontBright = bright;
        if (int.TryParse(state[9], out int kelvin)) FrontKelvin = kelvin;
    }

    bool Wanted => !_stop && engine.Config.Lamp;

    void Run()
    {
        using var timer = new PreciseTimer();
        string? err = null;
        while (!_stop)
        {
            if (!Wanted) { State = LampState.Off; _link.Dispose(); Thread.Sleep(100); continue; }
            if (State == LampState.Off) State = LampState.Searching;
            try
            {
                if ((Search ?? Find)() is { } found) { Follow(found.Ip, found.Reply, timer, () => err = null); continue; }
                if (Wanted) State = LampState.NotFound;
            }
            catch (Exception e)
            {
                State = LampState.Searching;
                if (err != e.Message) Log.Write("Лампа: " + (err = e.Message));
            }
            for (int i = 0; i < 10 && Wanted; i++) Thread.Sleep(100);
        }
        _link.Dispose();
    }

    /// Веде лампу, доки її не вимкнуть у налаштуваннях. Будь-який збій — виняток, і Run шукає лампу знову.
    void Follow(IPAddress ip, string reply, PreciseTimer timer, Action connected)
    {
        var state = _link.Read(ip);
        if (state != null && _frontRetry == 0) Front = state[7] == "on";
        if (state != null && _lookRetry == 0) ShowLook(state);
        using var udp = new UdpClient();
        udp.Client.ReceiveTimeout = 1500;
        udp.Connect(ip, UdpPort);
        Send(udp, Command("udp_sess_new", ""));
        string token = Regex.Match(Receive(udp), "\"token\":\\s*\"([0-9A-Za-z]+)\"").Groups[1].Value;
        if (token == "") throw new IOException("лампа не відкрила сесію");
        Log.Write("Лампа: підключено " + ip);
        State = LampState.Running;
        connected();

        var clock = Stopwatch.StartNew();
        double sent = -1000, asked = 0, heard = 0, read = -3500, looked = 0;
        (int Rgb, int Bright) last = (0xFFFFFF, 0);
        Task<string[]?>? reading = null; // у фоні: під потоком кольорів лампа буває повільна, а світло чекати не має
        long readAt = 0;
        while (Wanted)
        {
            double now = clock.Elapsed.TotalMilliseconds;
            while (udp.Available > 0)
            {
                string said = Receive(udp);
                if (said.Contains("\"error\"")) throw new IOException("відкриваю нову сесію: " + Regex.Match(said, "\"message\":\\s*\"([^\"]*)").Groups[1].Value);
                heard = now;
            }
            if (now - heard > 12_000) throw new IOException("не відповідає");
            if (now - asked > 4000) { Send(udp, Command("udp_sess_keep_alive", "\"keeplive_interval\",\"10\"", token)); asked = now; }

            int front = Interlocked.Exchange(ref _frontAsk, 0);
            if (front != 0)
            {
                Send(udp, Command("set_power", $"\"{(front > 0 ? "on" : "off")}\",\"smooth\",300", token));
                _frontRetry = Math.Abs(front) == 1 ? front * 2 : 0;
                read = now - 3500; // звіримо за 1,5 с
            }
            if (now - looked > 100) // повзунок тягнуть швидко, а лампі вистачить 10 команд на секунду
            {
                int bright = Interlocked.Exchange(ref _brightAsk, 0), kelvin = Interlocked.Exchange(ref _kelvinAsk, 0);
                if (bright != 0) Send(udp, Command("set_bright", $"{bright},\"sudden\",0", token));
                if (kelvin != 0) Send(udp, Command("set_ct_abx", $"{kelvin},\"sudden\",0", token));
                if (bright != 0 || kelvin != 0) { looked = now; read = now - 3500; }
            }
            if (reading == null && now - read > 5000)
            {
                (read, readAt) = (now, Environment.TickCount64);
                reading = Task.Run(() => _link.Read(ip, 3000));
            }
            if (reading is { IsCompleted: true })
            {
                // якщо питали до натискання у вікні або одразу після нього, відповідь ще стара
                if (reading.GetAwaiter().GetResult() is { } s && readAt - Interlocked.Read(ref _frontSet) > 1000)
                {
                    bool on = s[7] == "on";
                    if (_frontRetry != 0 && on != _frontRetry > 0) Interlocked.CompareExchange(ref _frontAsk, _frontRetry, 0);
                    else Front = on;
                    _frontRetry = 0;
                    if (Interlocked.Exchange(ref _lookRetry, 0) == 1 && on && (s[8] != FrontBright.ToString() || s[9] != FrontKelvin.ToString()))
                    {
                        Interlocked.CompareExchange(ref _brightAsk, FrontBright, 0);
                        Interlocked.CompareExchange(ref _kelvinAsk, FrontKelvin, 0);
                    }
                    else ShowLook(s);
                }
                reading = null;
            }

            var cfg = engine.Config;
            if (cfg.LampBack == LampBack.Own)
            {
                if (_before != null) Restore(udp, ip, token);
                timer.Wait(40);
                continue;
            }
            _before ??= _link.Read(ip) ?? Guess(reply);
            var rgb = Dark || !cfg.Enabled && cfg.LampBack == LampBack.Color ? null
                : cfg.LampBack == LampBack.Color ? Hex(cfg.LampColor)
                : engine.View is { } v ? Leds.TopMiddle(v.Colors, v.Cells) : null;
            var next = rgb == null ? (last.Rgb, 0) : Frame(rgb, cfg, last);
            if (next != last || now - sent > 500) // повторюємо й без змін: пакет міг загубитись
            {
                Send(udp, Command("bg_set_scene", $"\"color\",{next.Item1},{next.Item2},0,\"sudden\"", token));
                (last, sent) = (next, now);
            }
            timer.Wait(40); // 25 кадрів на секунду, лампа тримає і 30
        }
        if (_before != null) Restore(udp, ip, token);
    }

    /// Повертає лампі попередній вигляд і звіряє, чи вона його прийняла.
    void Restore(UdpClient udp, IPAddress ip, string token)
    {
        var was = _before!;
        _before = null;
        int N(int i) => int.TryParse(was[i], out int n) ? n : 0;
        int bright = Math.Max(1, N(1));
        string look = was[2] switch
        {
            "2" => $"\"ct\",{N(4)},{bright}",
            "3" => $"\"hsv\",{N(5)},{N(6)},{bright}",
            _ => $"\"color\",{N(3)},{bright}",
        };
        string power = Dark || was[0] != "on" ? "off" : "on";
        string[]? now = null;
        for (int i = 0; i < 4; i++)
        {
            Send(udp, Command("bg_set_scene", look, token));
            // спершу колір, потім вимкнення: інакше лампа запам'ятає останній тьмяний кадр
            if (power == "off") { Thread.Sleep(40); Send(udp, Command("bg_set_power", "\"off\",\"sudden\",0", token)); }
            Thread.Sleep(200);
            now = _link.Read(ip); // якщо лампа мовчить, просто надсилаємо ще раз
            if (now != null && now[0] == power && now[1] == bright.ToString() && now[2] == was[2] && (was[2] != "1" || now[3] == was[3])) return;
        }
        if (now != null) Log.Write("Лампа: не вдалося повернути попередній колір");
    }

    /// Колір і яскравість (0..100) для лампи. last потрібен, щоб вона не блимала на межі темряви.
    public static (int Rgb, int Bright) Frame(float[] rgb, Config cfg, (int Rgb, int Bright) last)
    {
        var c = rgb.Select(x => MathF.Pow(x, cfg.Gamma)).ToArray();
        float peak = c.Max(), level = 100 * peak * cfg.LampBrightness * (cfg.LampBack == LampBack.Strip ? cfg.Brightness : 1);
        // чорний колір лампа ігнорує, гасить її лише яскравість 0
        if (level < (last.Bright == 0 ? 1 : 0.5f)) return (last.Rgb, 0);
        return (c.Aggregate(0, (a, x) => a << 8 | (int)MathF.Round(255 * x / peak)), Math.Clamp((int)MathF.Round(level), 1, 100));
    }

    static float[] Hex(string color)
    {
        int c = Convert.ToInt32(color[1..], 16);
        return [(c >> 16) / 255f, (c >> 8 & 255) / 255f, (c & 255) / 255f];
    }

    public static string Command(string method, string args, string? token = null, int id = 1) =>
        $"{{\"id\":{id},\"method\":\"{method}\",\"params\":[{args}]" + (token == null ? "}" : $",\"token\":\"{token}\"}}");

    /// Чи вміє лампа з цієї відповіді на пошук те, що нам треба: кольорове світло ззаду і сесію UDP.
    public static bool Suits(string reply)
    {
        var can = Regex.Match(reply, @"^support:(.*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase).Groups[1].Value.Split((char[]?)null);
        return can.Contains("bg_set_scene") && can.Contains("udp_sess_new");
    }

    /// Стан із відповіді на пошук, коли прочитати його не вдалося. Яскравості задньої підсвітки там нема, беремо 50.
    public static string[] Guess(string reply)
    {
        string Field(string name) => Regex.Match(reply, $@"^{name}:[ \t]*(\w*)", RegexOptions.Multiline | RegexOptions.IgnoreCase).Groups[1].Value;
        return [Field("power"), "50", "1", Field("rgb"), "", "", "", ""];
    }

    (IPAddress Ip, string Reply)? Find()
    {
        var ask = Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1982\r\nMAN: \"ssdp:discover\"\r\nST: wifi_bulb\r\n");
        var group = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1982);
        var sockets = new List<UdpClient>();
        try
        {
            // питаємо через кожен адаптер, бо з VPN чи віртуальною мережею типовий веде не туди
            foreach (var a in NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses).Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork))
                try { sockets.Add(new UdpClient(new IPEndPoint(a.Address, 0))); } catch (SocketException) { }

            for (int i = 0; i < 20 && Wanted; i++)
            {
                if (i % 5 == 0) foreach (var u in sockets) try { u.Send(ask, ask.Length, group); } catch (SocketException) { }
                Thread.Sleep(100);
                foreach (var u in sockets)
                    while (u.Available > 0)
                    {
                        var from = new IPEndPoint(IPAddress.Any, 0);
                        string reply = Encoding.UTF8.GetString(u.Receive(ref from));
                        if (Suits(reply)) return (from.Address, reply);
                    }
            }
            return null;
        }
        finally { sockets.ForEach(u => u.Dispose()); }
    }

    /// Запитання про стан лампи. Вона тримає лише кілька з'єднань TCP і довго їх звільняє, тому наше одне на весь час,
    /// а після збою нова спроба не раніше ніж за 30 с. Кольори від цього не залежать.
    sealed class Link : IDisposable
    {
        IPAddress? _ip;
        TcpClient? _tcp;
        StreamReader? _in;
        int _id;
        long _retry;

        /// null, якщо лампа зараз не відповідає.
        public string[]? Read(IPAddress ip, int wait = 700)
        {
            if (!Monitor.TryEnter(this, wait)) return null;
            try { return Ask(ip, wait); }
            finally { Monitor.Exit(this); }
        }

        string[]? Ask(IPAddress ip, int wait)
        {
            if (!ip.Equals(_ip)) { Dispose(); _ip = ip; _retry = 0; }
            if (_tcp == null && Environment.TickCount64 < _retry) return null;
            try
            {
                if (_tcp == null)
                {
                    _tcp = new TcpClient { SendTimeout = 700 };
                    using var limit = new CancellationTokenSource(wait);
                    _tcp.ConnectAsync(ip, TcpPort, limit.Token).AsTask().GetAwaiter().GetResult();
                    _in = new StreamReader(_tcp.GetStream());
                }
                _tcp.ReceiveTimeout = wait;
                _tcp.GetStream().Write(Encoding.ASCII.GetBytes(Command("get_prop",
                    "\"bg_power\",\"bg_bright\",\"bg_lmode\",\"bg_rgb\",\"bg_ct\",\"bg_hue\",\"bg_sat\",\"main_power\",\"bright\",\"ct\"", id: ++_id) + "\r\n"));
                while (_in!.ReadLine() is { } line) // перед відповіддю лампа може вставити повідомлення про зміни
                {
                    using var j = JsonDocument.Parse(line);
                    if (!j.RootElement.TryGetProperty("id", out var id) || id.GetInt32() != _id) continue;
                    if (j.RootElement.TryGetProperty("result", out var res) && res.GetArrayLength() == 10) return res.EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
                    break;
                }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or SocketException or JsonException) { }
            Dispose();
            _retry = Environment.TickCount64 + 30_000;
            return null;
        }

        public void Dispose() { lock (this) { _tcp?.Dispose(); _tcp = null; } }
    }

    static void Send(UdpClient udp, string json) => udp.Send(Encoding.ASCII.GetBytes(json + "\r\n"));
    static string Receive(UdpClient udp) { IPEndPoint? from = null; return Encoding.UTF8.GetString(udp.Receive(ref from)); }
}
