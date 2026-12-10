using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using IPhoneControl.AgentProtocol;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace IPhoneControl.App;

/// <summary>Captures only the window explicitly selected for the phone preview.
/// Uses the Windows compositor so GPU/elevated viewers do not need PrintWindow support.
/// Never creates a monitor capture item or falls back to desktop/screen-region capture.</summary>
internal sealed class SelectedWindowCapture
{
    private readonly object sync = new();
    private nint source;
    private uint processId;
    private long processStarted;
    private string title = "";
    private Task<AgentScreenshot>? pending;

    public void Select(nint handle)
    {
        lock (sync)
        {
            if (handle == 0) { source = 0; processId = 0; processStarted = 0; title = ""; return; }
            try
            {
                if (!IsWindow(handle)) throw CaptureError("The selected viewer is no longer open. Select it again.");
                GetWindowThreadProcessId(handle, out uint pid);
                using var process = Process.GetProcessById((int)pid);
                long started = process.StartTime.ToUniversalTime().Ticks;
                string selectedTitle = WindowTitle(handle);
                source = handle; processId = pid; processStarted = started; title = selectedTitle;
            }
            catch (AgentCommandException) { throw; }
            catch { throw CaptureError("Windows could not identify the selected viewer. Restore it and select it again."); }
        }
    }

    public async Task<AgentScreenshot> CaptureAsync(CancellationToken token)
    {
        Task<AgentScreenshot> task;
        lock (sync)
        {
            if (pending is { IsCompleted: false }) throw CaptureError("The selected viewer is still responding to a previous capture.");
            if (source == 0) throw CaptureError("Select a phone screen window before requesting an image.");
            var handle = source; var pid = processId; var started = processStarted; var selectedTitle = title;
            var captureLifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
            captureLifetime.CancelAfter(TimeSpan.FromSeconds(4));
            // The worker owns this source until native frame/encoding operations and their
            // disposal finish. A caller timeout must also cancel the underlying WGC session.
            task = pending = Task.Run(async () =>
            {
                using (captureLifetime)
                    return await CaptureWindowAsync(handle, pid, started, selectedTitle, captureLifetime.Token).ConfigureAwait(false);
            });
        }
        try { return await task.WaitAsync(TimeSpan.FromSeconds(4), token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw CaptureError("The selected viewer did not produce an image in time. Restore its window and retry."); }
        catch (OperationCanceledException) { throw; }
        catch (TimeoutException) { throw CaptureError("The selected viewer did not produce an image in time. Restore its window and retry."); }
        catch (AgentCommandException) { throw; }
        catch (Exception ex)
        {
            var error = CaptureError("Windows could not capture the selected viewer. Restore the viewer, keep it open, and select it again.");
            error.Data["NativeHResult"] = ex.HResult; // Local diagnostics only; not included in the protocol.
            throw error;
        }
    }

    private static async Task<AgentScreenshot> CaptureWindowAsync(nint handle, uint pid, long started, string selectedTitle, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ValidateWindow(handle, pid, started, selectedTitle);
        if (!GraphicsCaptureSession.IsSupported()) throw CaptureError("Windows graphics capture is not available on this computer.");

        // Explicit selected HWND only. No monitor/desktop identifier or coordinate capture.
        var item = CreateItemForWindow(handle);
        var size = item.Size;
        CheckSize(size.Width, size.Height);
        using var device = CreateDirect3DDevice();
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device,
            DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, size);
        using var session = pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled = true;
        // Keep the system capture border; no borderless or exclusion overrides.
        session.StartCapture();

        Direct3D11CaptureFrame? frame = null;
        var wait = Stopwatch.StartNew();
        while (frame is null)
        {
            token.ThrowIfCancellationRequested();
            frame = pool.TryGetNextFrame();
            if (frame is null)
            {
                if (wait.Elapsed > TimeSpan.FromSeconds(3)) throw CaptureError("The selected viewer did not provide a frame. Keep it restored and retry.");
                await Task.Delay(20, token).ConfigureAwait(false);
            }
        }
        using (frame)
        {
            if (frame.ContentSize.Width != size.Width || frame.ContentSize.Height != size.Height)
                throw CaptureError("The viewer changed size during capture. Retry after resizing finishes.");
            using var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface).AsTask(token).ConfigureAwait(false);
            using var stream = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream).AsTask(token).ConfigureAwait(false);
            encoder.SetSoftwareBitmap(bitmap);
            await encoder.FlushAsync().AsTask(token).ConfigureAwait(false);
            if (stream.Size > 8 * 1024 * 1024) throw CaptureError("The selected viewer image is too large. Make its window smaller and retry.");
            ValidateWindow(handle, pid, started, selectedTitle);
            token.ThrowIfCancellationRequested();
            using var reader = new DataReader(stream.GetInputStreamAt(0));
            await reader.LoadAsync((uint)stream.Size).AsTask(token).ConfigureAwait(false);
            var bytes = new byte[(int)stream.Size];
            reader.ReadBytes(bytes);
            return new AgentScreenshot(Convert.ToBase64String(bytes), bitmap.PixelWidth, bitmap.PixelHeight, DateTimeOffset.UtcNow);
        }
    }

    private static void ValidateWindow(nint handle, uint pid, long started, string selectedTitle)
    {
        if (!IsWindow(handle) || IsIconic(handle)) throw CaptureError("Restore the selected phone viewer before capturing.");
        GetWindowThreadProcessId(handle, out uint actualPid);
        using var process = Process.GetProcessById((int)actualPid);
        if (actualPid != pid || process.StartTime.ToUniversalTime().Ticks != started || WindowTitle(handle) != selectedTitle)
            throw CaptureError("The selected viewer changed. Select the phone viewer again.");
    }

    private static void CheckSize(int width, int height)
    {
        if (width < 10 || height < 10 || width > 4096 || height > 4096 || (long)width * height > 12_000_000)
            throw CaptureError("The selected viewer size is unsupported. Resize its window and retry.");
    }

    private static GraphicsCaptureItem CreateItemForWindow(nint handle)
    {
        const string runtimeClass = "Windows.Graphics.Capture.GraphicsCaptureItem";
        Guid interopId = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
        Guid itemId = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        nint className = 0, factory = 0, item = 0;
        object? factoryObject = null;
        try
        {
            Marshal.ThrowExceptionForHR(WindowsCreateString(runtimeClass, runtimeClass.Length, out className));
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(className, ref interopId, out factory));
            factoryObject = Marshal.GetObjectForIUnknown(factory);
            var interop = (IGraphicsCaptureItemInterop)factoryObject;
            Marshal.ThrowExceptionForHR(interop.CreateForWindow(handle, ref itemId, out item));
            return WinRT.MarshalInspectable<GraphicsCaptureItem>.FromAbi(item);
        }
        finally
        {
            if (item != 0) Marshal.Release(item);
            if (factoryObject is not null && Marshal.IsComObject(factoryObject)) Marshal.ReleaseComObject(factoryObject);
            if (factory != 0) Marshal.Release(factory);
            if (className != 0) WindowsDeleteString(className);
        }
    }

    private static IDirect3DDevice CreateDirect3DDevice()
    {
        nint device = 0, context = 0, dxgi = 0, inspectable = 0;
        try
        {
            // D3D_DRIVER_TYPE_HARDWARE, BGRA_SUPPORT, D3D11_SDK_VERSION.
            Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, out device, out _, out context));
            Guid dxgiId = new("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device, ref dxgiId, out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out inspectable));
            return WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
        }
        finally
        {
            if (inspectable != 0) Marshal.Release(inspectable);
            if (dxgi != 0) Marshal.Release(dxgi);
            if (context != 0) Marshal.Release(context);
            if (device != 0) Marshal.Release(device);
        }
    }

    private static AgentCommandException CaptureError(string message) => new("capture_unavailable", message);
    private static string WindowTitle(nint handle)
    {
        var text = new StringBuilder(1024);
        GetWindowText(handle, text, text.Capacity);
        return text.ToString();
    }
    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        [PreserveSig] int CreateForWindow(nint window, ref Guid iid, out nint result);
        [PreserveSig] int CreateForMonitor(nint monitor, ref Guid iid, out nint result);
    }
    [DllImport("user32.dll")] private static extern bool IsWindow(nint handle);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint handle);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint handle, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint handle, StringBuilder text, int length);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string source, int length, out nint value);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(nint value);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(nint name, ref Guid iid, out nint factory);
    [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(nint adapter, int driverType, nint software, uint flags,
        nint featureLevels, uint featureLevelCount, uint sdkVersion, out nint device, out int featureLevel, out nint context);
    [DllImport("d3d11.dll")] private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);
}

