using System.Runtime.InteropServices;

namespace Alana;

internal static class DesktopPlacement
{
    private const uint MonitorDefaultToNearest = 2;
    private const uint KeepSizeOrderAndActivation = 0x0001 | 0x0004 | 0x0010;

    public static DesktopPosition? GetPosition(nint window) =>
        GetWindowRect(window, out var rectangle) ? new(rectangle.Left, rectangle.Top) : null;

    public static double Scale(nint window) => Math.Max(GetDpiForWindow(window), 96u) / 96.0;

    public static void Move(nint window, int x, int y) =>
        SetWindowPos(window, 0, x, y, 0, 0, KeepSizeOrderAndActivation);

    public static void Place(nint window, DesktopPosition? restore)
    {
        if (!GetWindowRect(window, out var rectangle))
            return;
        var monitor = MonitorFromPoint(new PixelPoint(restore?.X ?? 0, restore?.Y ?? 0), MonitorDefaultToNearest);
        if (!TryGetWorkArea(monitor, out var work))
            return;

        int margin = (int)Math.Round(24 * Scale(window));
        int x = restore?.X ?? work.Right - rectangle.Width - margin;
        int y = restore?.Y ?? work.Bottom - rectangle.Height - margin;
        Move(window, Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - rectangle.Width)),
            Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - rectangle.Height)));
        KeepVisible(window, snap: false);
    }

    public static void KeepVisible(nint window, bool snap)
    {
        if (!GetWindowRect(window, out var rectangle) ||
            !TryGetWorkArea(MonitorFromWindow(window, MonitorDefaultToNearest), out var work))
            return;

        int threshold = snap ? (int)Math.Round(16 * Scale(window)) : 0;
        int x = FitAxis(rectangle.Left, rectangle.Width, work.Left, work.Right, threshold);
        int y = FitAxis(rectangle.Top, rectangle.Height, work.Top, work.Bottom, threshold);
        if (x != rectangle.Left || y != rectangle.Top)
            Move(window, x, y);
    }

    internal static int FitAxis(int start, int length, int workStart, int workEnd, int threshold)
    {
        int furthest = Math.Max(workStart, workEnd - length);
        int nearDistance = start - workStart;
        int farDistance = furthest - start;
        if (Math.Min(nearDistance, farDistance) <= threshold)
            return nearDistance <= farDistance ? workStart : furthest;
        return start;
    }

    private static bool TryGetWorkArea(nint monitor, out PixelRect work)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        bool success = monitor != 0 && GetMonitorInfo(monitor, ref info);
        work = info.Work;
        return success;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct PixelPoint(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private struct PixelRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public PixelRect Monitor;
        public PixelRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetWindowRect(nint window, out PixelRect rectangle);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromPoint(PixelPoint point, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", ExactSpelling = true)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
