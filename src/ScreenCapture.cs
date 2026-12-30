using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Lightspill;

/// Захват одного екрана через DXGI Desktop Duplication, зменшення картинки робить відеокарта.
sealed class ScreenCapture : IDisposable
{
    readonly ID3D11Device _dev;
    readonly ID3D11DeviceContext _ctx;
    readonly IDXGIOutputDuplication _dup;
    ID3D11Texture2D? _mips, _staging;
    ID3D11ShaderResourceView? _srv;
    int _mip;

    public string Info { get; }

    /// monitor — назва на зразок \\.\DISPLAY1; порожня або вже відключений монітор означає основний екран.
    public ScreenCapture(string monitor)
    {
        if (System.Windows.Forms.Screen.AllScreens.All(s => s.DeviceName != monitor)) monitor = "";
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
        {
            using var _ = adapter;
            for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
            {
                using var __ = output;
                var rc = output.Description.DesktopCoordinates;
                if (monitor != "" ? output.Description.DeviceName != monitor : rc.Left != 0 || rc.Top != 0) continue; // основний завжди в (0,0)

                D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, null!, out _dev!, out _ctx!).CheckError();
                try
                {
                    // без цього гра, що вантажить GPU на 100%, гальмує підсвітку
                    try { using var dx = _dev.QueryInterface<IDXGIDevice>(); dx.SetGPUThreadPriority(7); } catch (SharpGen.Runtime.SharpGenException) { }
                    using var out5 = output.QueryInterface<IDXGIOutput5>();
                    _dup = out5.DuplicateOutput1(_dev, new[] { Format.R16G16B16A16_Float, Format.B8G8R8A8_UNorm });
                }
                catch { _ctx.Dispose(); _dev.Dispose(); throw; }
                using var out6 = output.QueryInterfaceOrNull<IDXGIOutput6>();
                Info = $"{adapter.Description1.Description}, {rc.Right - rc.Left}x{rc.Bottom - rc.Top}, {_dup.Description.ModeDescription.Format}, {out6?.Description1.ColorSpace}";
                return;
            }
        }
        throw new InvalidOperationException("Екран не знайдено");
    }

    /// null — нового кадру нема. Кидає SharpGenException, коли захват треба створити заново.
    public Frame? Grab(uint timeoutMs)
    {
        var hr = _dup.AcquireNextFrame(timeoutMs, out var info, out var res);
        if (hr == Vortice.DXGI.ResultCode.WaitTimeout) return null;
        hr.CheckError();
        try
        {
            using var _ = res;
            if (info.LastPresentTime == 0) return null; // рухалась лише мишка
            using var tex = res!.QueryInterface<ID3D11Texture2D>();
            var d = tex.Description;
            if (_mips == null)
            {
                _mip = Math.Max(0, (int)Math.Log2(Math.Min(d.Width, d.Height) / 64.0)); // коротка сторона стає 64-127 пікселів
                _mips = _dev.CreateTexture2D(new Texture2DDescription(d.Format, d.Width, d.Height, 1, 0,
                    BindFlags.RenderTarget | BindFlags.ShaderResource, ResourceUsage.Default, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.GenerateMips));
                _srv = _dev.CreateShaderResourceView(_mips);
                _staging = _dev.CreateTexture2D(new Texture2DDescription(d.Format, Math.Max(1, d.Width >> _mip), Math.Max(1, d.Height >> _mip), 1, 1,
                    BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
            }
            _ctx.CopySubresourceRegion(_mips, 0, 0, 0, 0, tex, 0);
            _ctx.GenerateMips(_srv!);
            _ctx.CopySubresourceRegion(_staging!, 0, 0, 0, 0, _mips, (uint)_mip);
            return Read(d.Format);
        }
        finally { _dup.ReleaseFrame(); }
    }

    Frame Read(Format format)
    {
        var d = _staging!.Description;
        int w = (int)d.Width, h = (int)d.Height;
        var rgb = new float[w * h * 3];
        var map = _ctx.Map(_staging, 0, MapMode.Read);
        try
        {
            for (int y = 0; y < h; y++)
            {
                var row = map.DataPointer + y * (int)map.RowPitch;
                for (int x = 0; x < w; x++)
                    for (int c = 0; c < 3; c++)
                        rgb[(y * w + x) * 3 + c] = format == Format.R16G16B16A16_Float
                            ? FromHdr((float)BitConverter.Int16BitsToHalf(Marshal.ReadInt16(row, x * 8 + c * 2)))
                            : Marshal.ReadByte(row, x * 4 + 2 - c) / 255f;
            }
        }
        finally { _ctx.Unmap(_staging, 0); }
        return new Frame(w, h, rgb);
    }

    // shortcut: білий SDR вважаємо 200 ніт (2.5 scRGB), уточнити, якщо в HDR кольори затемні чи засвітлі
    static float FromHdr(float v)
    {
        v = Math.Clamp(v / 2.5f, 0, 1);
        return v <= 0.0031308f ? v * 12.92f : 1.055f * MathF.Pow(v, 1 / 2.4f) - 0.055f;
    }

    public void Dispose()
    {
        _srv?.Dispose(); _mips?.Dispose(); _staging?.Dispose();
        _dup.Dispose(); _ctx.Dispose(); _dev.Dispose();
    }
}
