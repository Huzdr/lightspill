using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Runtime.InteropServices;

namespace Lightspill;

enum State { Connecting, NoPort, PortMissing, PortBusy, ScreenError, NoLeds, Off, Running }

/// Фоновий цикл: екран -> зони -> згладжування -> COM-порт. Сам відновлюється після збоїв.
sealed class Engine(Config config)
{
    public sealed record Snapshot(Config Config, Cell[] Cells, float[] Colors);

    /// Незмінна копія налаштувань; щоб щось змінити, присвой нову.
    public volatile Config Config = config;
    public volatile bool Test;
    public volatile State State = State.Connecting;
    public volatile Snapshot? View;
    public volatile Frame? Picture; // зменшена картинка екрана, поки режим її бере
    public volatile int Fps;

    // лише для самоперевірки
    public volatile bool ForceLost;
    public volatile float[]? LastZones;
    public int Captures;

    volatile bool _stop;
    Thread? _thread;
    SerialPort? _port;

    public void Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Stop() { _stop = true; _thread?.Join(3000); }

    void Run()
    {
        using var timer = new PreciseTimer();
        var clock = Stopwatch.StartNew();
        double Now() => clock.Elapsed.TotalMilliseconds;

        Config? cfg = null;
        Cell[] cells = [];
        float[] target = [], cur = [];
        ScreenCapture? cap = null;
        Frame? frame = null;
        var bars = new BlackBars();
        State portState = State.Connecting;
        string? capErr = null, portErr = null;
        double capRetry = 0, portRetry = 0, portReady = 0, last = 0, phase = 0, fpsSince = 0;
        int sent = 0;

        while (!_stop)
        {
            double start = Now();
            var next = Config;
            bool changed = !ReferenceEquals(next, cfg);
            if (changed)
            {
                bool otherPort = cfg == null || next.Port != cfg.Port || next.Baud != cfg.Baud;
                // гасимо стрічку перед зміною порту чи довжини, щоб не лишились увімкнені хвости
                if (cfg != null && (otherPort || next.Count != cfg.Count) && start >= portReady) Send(new float[cfg.Count * 3], cfg);
                if (otherPort) { ClosePort(); portRetry = 0; portErr = null; portState = State.Connecting; }
                if (cfg != null && next.Monitor != cfg.Monitor) { cap?.Dispose(); cap = null; frame = null; capRetry = 0; }
                if (cur.Length != next.Count * 3) { cur = new float[next.Count * 3]; target = new float[next.Count * 3]; }
                cells = Leds.Layout(next);
                cfg = next;
            }

            if (_port == null && cfg!.Port == "") portState = State.NoPort;
            else if (_port == null && start >= portRetry && cfg != null)
            {
                var p = new SerialPort(cfg.Port, cfg.Baud) { WriteTimeout = 500 };
                try
                {
                    p.Open();
                    _port = p; portErr = null; portState = State.Connecting;
                    portReady = Now() + 2000; // плата перезавантажується при відкритті порту
                    Log.Write("Відкрито " + cfg.Port);
                }
                catch (Exception e)
                {
                    p.Dispose();
                    portRetry = Now() + 2000;
                    portState = e is UnauthorizedAccessException ? State.PortBusy : State.PortMissing;
                    if (portErr != e.Message) Log.Write("Порт: " + (portErr = e.Message));
                }
            }

            bool useScreen = cfg!.Enabled && cfg.Mode == LightMode.Screen && !Test;
            if (useScreen && cap == null && start >= capRetry)
                try { cap = new ScreenCapture(cfg.Monitor); capErr = null; Captures++; Log.Write("Захват: " + cap.Info); }
                catch (Exception e) { capRetry = Now() + 500; if (capErr != e.Message) Log.Write("Захват: " + (capErr = e.Message)); }

            if (useScreen && cap != null)
                try
                {
                    if (ForceLost) { ForceLost = false; throw new InvalidOperationException("перевірка відновлення"); }
                    var fresh = cap.Grab(0);
                    frame = fresh ?? frame;
                    if (frame != null && (fresh != null || changed || !bars.Settled))
                    {
                        bars.Update(frame, start / 1000);
                        LastZones = Leds.Zones(frame, cells, bars.X, bars.Y);
                        target = Leds.Lift(LastZones, cfg);
                    }
                }
                catch (Exception e) { Log.Write("Захват втрачено, відновлюю: " + e.Message); cap.Dispose(); cap = null; }

            Picture = useScreen && cap != null ? frame : null;

            float k = cfg.SmoothingMs <= 0 ? 1 : 1 - MathF.Exp(-(float)(start - last) / cfg.SmoothingMs);
            phase += (start - last) / 1000 * cfg.Speed; // накопичуємо, щоб зміна швидкості не давала стрибка
            last = start;
            var goal = Test ? Leds.TestPattern(cells) : !cfg.Enabled ? null : useScreen ? target : Effects.Render(cfg, phase);
            for (int i = 0; i < cur.Length; i++) cur[i] += ((goal?[i] ?? 0) - cur[i]) * k;
            View = new(cfg, cells, (float[])cur.Clone());

            // шлемо завжди, навіть коли картинка стоїть: прошивки Adalight гаснуть без даних
            if (_port != null && start >= portReady)
            {
                portState = State.Running;
                if (Send(cur, cfg)) sent++;
                else { portState = State.Connecting; portRetry = Now() + 1000; }
            }
            if (start - fpsSince >= 1000) { Fps = (int)Math.Round(sent * 1000 / (start - fpsSince)); sent = 0; fpsSince = start; }

            State = portState != State.Running ? portState
                : cfg.Count == 0 ? State.NoLeds
                : !cfg.Enabled && !Test ? State.Off
                : useScreen && capErr != null ? State.ScreenError
                : State.Running;

            double rest = 1000 / Math.Min(cfg.Fps, Leds.MaxFps(cfg)) - (Now() - start);
            if (rest > 0) timer.Wait(rest);
        }
        if (cfg != null) Send(new float[cfg.Count * 3], cfg);
        ClosePort();
        cap?.Dispose();
    }

    bool Send(float[] rgb, Config cfg)
    {
        if (_port == null) return false;
        if (rgb.Length == 0) return true;
        try { var p = Leds.Packet(rgb, cfg); _port.Write(p, 0, p.Length); return true; }
        catch (Exception e) { Log.Write("Порт відпав: " + e.Message); ClosePort(); return false; }
    }

    void ClosePort()
    {
        try { _port?.Dispose(); } catch (IOException) { }
        _port = null;
    }
}

/// Thread.Sleep у Windows округлює до 15,6 мс, і замість 50 кадрів виходить 32.
sealed class PreciseTimer : IDisposable
{
    [DllImport("kernel32.dll")] static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, IntPtr name, uint flags, uint access);
    [DllImport("kernel32.dll")] static extern bool SetWaitableTimer(IntPtr timer, in long due, int period, IntPtr routine, IntPtr arg, bool resume);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint ms);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

    readonly IntPtr _timer = CreateWaitableTimerExW(0, 0, 2 /* HIGH_RESOLUTION, Windows 10 1803+ */, 0x1F0003);

    public void Wait(double ms)
    {
        if (_timer == 0 || !SetWaitableTimer(_timer, -(long)(ms * 10_000), 0, 0, 0, false)) Thread.Sleep((int)Math.Ceiling(ms));
        else WaitForSingleObject(_timer, 1000);
    }

    public void Dispose() { if (_timer != 0) CloseHandle(_timer); }
}

static class Log
{
    static readonly string FilePath = Path.Combine(AppContext.BaseDirectory, "lightspill.log");

    public static void Write(string s)
    {
        try
        {
            if (File.Exists(FilePath) && new FileInfo(FilePath).Length > 1_000_000) File.Delete(FilePath);
            File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {s}\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
