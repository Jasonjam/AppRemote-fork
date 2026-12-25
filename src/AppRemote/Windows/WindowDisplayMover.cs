using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AppRemote.Windows;

internal sealed record SavedWindowPlacement(
    string DisplayName, int ScreenX, int ScreenY, int ScreenWidth, int ScreenHeight,
    uint Flags, uint ShowCmd, int MinX, int MinY, int MaxX, int MaxY,
    int Left, int Top, int Right, int Bottom);

internal static class WindowDisplayMover
{
    private const uint NoZOrderNoActivate = 0x0014;

    public static int ActiveVirtualDisplayCount => GetVirtualScreens().Count;

    public static string GetKey(WindowEntry entry)
    {
        using var process = Process.GetProcessById(checked((int)entry.ProcessId));
        return $"{entry.ProcessId}:{entry.Handle}:{process.StartTime.ToUniversalTime().Ticks}";
    }

    public static bool HasOriginalPosition(WindowEntry entry, Dictionary<string, SavedWindowPlacement> positions)
        => positions.TryGetValue(GetKey(entry), out var saved) && IsOriginalDisplayAvailable(saved);

    public static void MoveToVirtual(WindowEntry entry, Dictionary<string, SavedWindowPlacement> positions)
    {
        EnsureWindow(entry);
        var screen = GetVirtualScreens().FirstOrDefault();
        if (screen is null) throw new InvalidOperationException("No active Virtual Display Driver monitor was found.");
        var current = Screen.FromHandle(entry.Handle);
        if (IsVirtual(current)) return;

        var placement = new WINDOWPLACEMENT { Length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!GetWindowPlacement(entry.Handle, ref placement)) throw new Win32Exception();
        var b = current.Bounds;
        positions[GetKey(entry)] = new SavedWindowPlacement(current.DeviceName, b.X, b.Y, b.Width, b.Height,
            placement.Flags, placement.ShowCmd, placement.MinPosition.X, placement.MinPosition.Y,
            placement.MaxPosition.X, placement.MaxPosition.Y, placement.NormalPosition.Left,
            placement.NormalPosition.Top, placement.NormalPosition.Right, placement.NormalPosition.Bottom);

        MoveToScreen(entry, screen);
    }

    public static void Restore(WindowEntry entry, Dictionary<string, SavedWindowPlacement> positions)
    {
        EnsureWindow(entry);
        var key = GetKey(entry);
        if (positions.TryGetValue(key, out var saved) && IsOriginalDisplayAvailable(saved))
        {
            var placement = new WINDOWPLACEMENT
            {
                Length = Marshal.SizeOf<WINDOWPLACEMENT>(),
                Flags = saved.Flags,
                ShowCmd = saved.ShowCmd,
                MinPosition = new POINT { X = saved.MinX, Y = saved.MinY },
                MaxPosition = new POINT { X = saved.MaxX, Y = saved.MaxY },
                NormalPosition = new RECT { Left = saved.Left, Top = saved.Top, Right = saved.Right, Bottom = saved.Bottom }
            };
            if (placement.ShowCmd == 1) placement.ShowCmd = 4; // SW_SHOWNOACTIVATE.
            if (!SetWindowPlacement(entry.Handle, ref placement)) throw new Win32Exception();
            positions.Remove(key);
            return;
        }

        var current = Screen.FromHandle(entry.Handle);
        if (!IsVirtual(current)) return;
        var physical = Screen.AllScreens.FirstOrDefault(s => s.Primary && !IsVirtual(s))
            ?? Screen.AllScreens.FirstOrDefault(s => !IsVirtual(s));
        if (physical is null) throw new InvalidOperationException("No physical display was found.");
        MoveToScreen(entry, physical);
        positions.Remove(key);
    }

    private static bool IsOriginalDisplayAvailable(SavedWindowPlacement saved)
        => Screen.AllScreens.Any(s => string.Equals(s.DeviceName, saved.DisplayName, StringComparison.OrdinalIgnoreCase)
            && s.Bounds.X == saved.ScreenX && s.Bounds.Y == saved.ScreenY
            && s.Bounds.Width == saved.ScreenWidth && s.Bounds.Height == saved.ScreenHeight
            && !IsVirtual(s));

    private static void MoveToScreen(WindowEntry entry, Screen screen)
    {
        if (IsIconic(entry.Handle) || IsZoomed(entry.Handle))
        {
            ShowWindow(entry.Handle, 4);
            if (IsIconic(entry.Handle) || IsZoomed(entry.Handle)) ShowWindow(entry.Handle, 9);
        }
        var b = screen.WorkingArea;
        if (!SetWindowPos(entry.Handle, 0, b.X, b.Y, b.Width, b.Height, NoZOrderNoActivate))
            throw new Win32Exception();
    }

    private static void EnsureWindow(WindowEntry entry)
    {
        if (!NativeWindows.IsSameWindow(entry)) throw new InvalidOperationException("The window has closed.");
    }

    private static bool IsVirtual(Screen screen)
        => GetVirtualScreens().Any(s => string.Equals(s.DeviceName, screen.DeviceName, StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<Screen> GetVirtualScreens()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (uint index = 0; ; index++)
        {
            var device = new DISPLAY_DEVICE { Size = Marshal.SizeOf<DISPLAY_DEVICE>() };
            if (!EnumDisplayDevices(null, index, ref device, 0)) break;
            if ((device.StateFlags & 1) == 0) continue;
            if (string.Equals(device.DeviceId, @"ROOT\MTTVDD", StringComparison.OrdinalIgnoreCase)
                || string.Equals(device.DeviceString, "Virtual Display Driver", StringComparison.OrdinalIgnoreCase))
                names.Add(device.DeviceName);
        }
        return Screen.AllScreens.Where(s => names.Contains(s.DeviceName)).ToArray();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public int Length;
        public uint Flags, ShowCmd;
        public POINT MinPosition, MaxPosition;
        public RECT NormalPosition;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DISPLAY_DEVICE display, uint flags);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowPlacement(nint hwnd, ref WINDOWPLACEMENT placement);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPlacement(nint hwnd, ref WINDOWPLACEMENT placement);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint hwnd);
}
