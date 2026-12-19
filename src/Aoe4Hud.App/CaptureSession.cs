using System.Drawing;
using System.Drawing.Imaging;
using Aoe4Hud.Core;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using SharpGen.Runtime;

namespace Aoe4Hud.App;

// 每个识别会话独占采集设备，允许用图像回放同一条识别链路。
internal interface IFrameSource : IDisposable
{
    string Method { get; }
    Dictionary<Guid, Scan> Read(ScreenReader reader, Profile profile, CancellationToken token);
}

internal sealed class CaptureSession : IFrameSource
{
    private ID3D11Device? device;
    private ID3D11DeviceContext? context;
    private IDXGIOutputDuplication? duplication;
    private ID3D11Texture2D? staging;
    public string Method { get; private set; } = "GDI";

    // 按桌面原点匹配主显示器，非标准旋转交给系统截图处理。
    internal CaptureSession(bool gpu = true)
    {
        if (!gpu) return;
        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint i = 0; factory.EnumAdapters1(i, out var adapter).Success; i++)
            {
                using (adapter)
                {
                    for (uint j = 0; adapter.EnumOutputs(j, out var output).Success; j++)
                    {
                        using (output)
                        {
                            var d = output.Description;
                            if (!d.AttachedToDesktop || d.DesktopCoordinates.Left != 0 || d.DesktopCoordinates.Top != 0 ||
                                d.Rotation != ModeRotation.Identity) continue;
                            D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport,
                                [FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0],
                                out device, out context).CheckError();
                            using var one = output.QueryInterface<IDXGIOutput1>();
                            duplication = one.DuplicateOutput(device);
                            return;
                        }
                    }
                }
            }
        }
        catch (Exception e) when (e is SharpGenException or DllNotFoundException or EntryPointNotFoundException)
        { Dispose(); }
    }

    // 仅在映射有效期间借用像素，裁剪完毕即释放，不缓存整屏画面。
    public Dictionary<Guid, Scan> Read(ScreenReader reader, Profile profile, CancellationToken token)
    {
        if (duplication != null)
        {
            try
            {
                var result = duplication.AcquireNextFrame(60, out _, out var source);
                if (result.Success)
                {
                    try
                    {
                        using var resource = source;
                        using var texture = source.QueryInterface<ID3D11Texture2D>();
                        var desc = texture.Description;
                        if (desc.Format == Format.B8G8R8A8_UNorm)
                        {
                            desc.Usage = ResourceUsage.Staging;
                            desc.BindFlags = BindFlags.None;
                            desc.CPUAccessFlags = CpuAccessFlags.Read;
                            desc.MiscFlags = ResourceOptionFlags.None;
                            staging ??= device!.CreateTexture2D(desc);
                            context!.CopyResource(staging, texture);
                            context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None, out var data).CheckError();
                            try
                            {
                                using var frame = new Bitmap((int)desc.Width, (int)desc.Height, (int)data.RowPitch,
                                    PixelFormat.Format32bppRgb, data.DataPointer);
                                Method = "DXGI";
                                return reader.Read(frame, profile, token);
                            }
                            finally { context.Unmap(staging, 0); }
                        }
                    }
                    finally { duplication.ReleaseFrame(); }
                }
                else if (result != Vortice.DXGI.ResultCode.WaitTimeout) Dispose();
            }
            catch (SharpGenException) { Dispose(); }
        }
        Method = "GDI";
        using var bitmap = ScreenReader.Capture();
        return reader.Read(bitmap, profile, token);
    }

    // 设备丢失时也可重复调用，随后退回 GDI。
    public void Dispose()
    {
        staging?.Dispose();
        staging = null;
        duplication?.Dispose();
        duplication = null;
        context?.Dispose();
        context = null;
        device?.Dispose();
        device = null;
    }
}
