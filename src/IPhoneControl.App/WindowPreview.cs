using System.Runtime.InteropServices;
using System.Text;

namespace IPhoneControl.App;

internal sealed record PreviewWindow(nint Handle, string Title)
{
    public override string ToString() => Title;
}

// DWM renders a live thumbnail of a window selected explicitly by the user.
// It never reads files or transmits pixels, and it does not alter the source window.
internal sealed class WindowPreview : IDisposable
{
    private nint thumbnail;
    public bool IsAttached => thumbnail != 0;

    public static List<PreviewWindow> ListWindows(nint excluded)
    {
        var windows = new List<PreviewWindow>();
        EnumWindows((hwnd, _) =>
        {
            if (hwnd == excluded || !IsWindowVisible(hwnd) || GetWindowTextLength(hwnd) == 0) return true;
            var title = new StringBuilder(512);
            GetWindowText(hwnd, title, title.Capacity);
            windows.Add(new PreviewWindow(hwnd, title.ToString()));
            return true;
        }, 0);
        return windows.OrderBy(w => w.Title).ToList();
    }

    public void Attach(nint destination, nint source)
    {
        Dispose();
        Marshal.ThrowExceptionForHR(DwmRegisterThumbnail(destination, source, out thumbnail));
    }

    public void Resize(Rectangle bounds)
    {
        if (thumbnail == 0) return;
        if (DwmQueryThumbnailSourceSize(thumbnail, out var size) != 0 || size.X <= 0 || size.Y <= 0) return;
        var scale = Math.Min((double)bounds.Width / size.X, (double)bounds.Height / size.Y);
        var width = Math.Max(1, (int)(size.X * scale));
        var height = Math.Max(1, (int)(size.Y * scale));
        var x = bounds.X + (bounds.Width - width) / 2;
        var y = bounds.Y + (bounds.Height - height) / 2;
        var props = new ThumbnailProperties
        {
            Flags = 1 | 4 | 8 | 16,
            Destination = new NativeRect { Left = x, Top = y, Right = x + width, Bottom = y + height },
            Opacity = 255,
            Visible = true,
            ClientOnly = true
        };
        Marshal.ThrowExceptionForHR(DwmUpdateThumbnailProperties(thumbnail, ref props));
    }

    public void Dispose()
    {
        if (thumbnail != 0) { DwmUnregisterThumbnail(thumbnail); thumbnail = 0; }
    }

    private delegate bool EnumProc(nint hwnd, nint param);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, nint param);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(nint hwnd);
    [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(nint destination, nint source, out nint thumbnail);
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(nint thumbnail);
    [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(nint thumbnail, out Point size);
    [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(nint thumbnail, ref ThumbnailProperties properties);
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct ThumbnailProperties
    {
        public uint Flags;
        public NativeRect Destination, Source;
        public byte Opacity;
        [MarshalAs(UnmanagedType.Bool)] public bool Visible;
        [MarshalAs(UnmanagedType.Bool)] public bool ClientOnly;
    }
}
