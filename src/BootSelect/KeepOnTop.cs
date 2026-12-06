using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BootSelect;

/// <summary>
/// Keeps the windows of the given processes that sit on a non-primary monitor topmost, so the secondary taskbar
/// doesn't cover them (Pinball FX's backglass). Waits up to 5 minutes for a process to appear, then re-checks every
/// 2 s until none of them runs any more (the game may recreate its windows, and the taskbar raises itself when
/// touched). Windows on the primary monitor are left alone. Smaller windows are kept above bigger ones on the same
/// monitor (the Dotmatrix over the Backglass).
/// </summary>
internal static class KeepOnTop
{
    public static void Run(List<string> processNames, Log log)
    {
        var appearDeadline = DateTime.Now.AddMinutes(5);
        var seenProcess = false;
        var done = new HashSet<nint>();
        while (true)
        {
            var pids = processNames.SelectMany(n => Process.GetProcessesByName(n)).Select(p => (uint)p.Id).ToHashSet();
            if (pids.Count == 0)
            {
                if (seenProcess) { log.Write("  keep-on-top: game closed"); return; }
                if (DateTime.Now > appearDeadline) { log.Write("  keep-on-top: game never started"); return; }
            }
            else
            {
                if (!seenProcess) log.Write($"  keep-on-top: watching {string.Join(", ", processNames)}");
                seenProcess = true;
                Apply(pids, done, log);
            }
            Thread.Sleep(2000);
        }
    }

    private static void Apply(HashSet<uint> pids, HashSet<nint> done, Log log)
    {
        // Windows we keep, in z-order (EnumWindows goes from top to bottom), with their monitor and area.
        var kept = new List<(nint Hwnd, nint Monitor, long Area)>();
        Native.EnumWindows((h, _) =>
        {
            Native.GetWindowThreadProcessId(h, out var pid);
            if (!pids.Contains(pid) || !Native.IsWindowVisible(h) || !Native.GetWindowRect(h, out var r)) return true;
            if (r.Right - r.Left < 100 || r.Bottom - r.Top < 100) return true;
            var monitor = Native.MonitorFromWindow(h, Native.MonitorDefaultToNull);
            var info = new Native.MonitorInfo { cbSize = Marshal.SizeOf<Native.MonitorInfo>() };
            if (monitor == 0 || !Native.GetMonitorInfo(monitor, ref info) || (info.dwFlags & Native.MonitorInfoPrimary) != 0)
                return true;
            var topmost = (Native.GetWindowLong(h, Native.GwlExStyle) & Native.WsExTopmost) != 0;
            // Pinball FX sizes its backglass to the work area (above the taskbar): stretch it to the whole monitor.
            var w = info.rcWork; var m = info.rcMonitor;
            var fillsWorkArea = r.Left == w.Left && r.Top == w.Top && r.Right == w.Right && r.Bottom == w.Bottom &&
                                (w.Bottom - w.Top != m.Bottom - m.Top || w.Right - w.Left != m.Right - m.Left);
            if (!topmost || fillsWorkArea || !done.Contains(h))
            {
                if (fillsWorkArea)
                    Native.SetWindowPos(h, Native.HwndTopmost, m.Left, m.Top, m.Right - m.Left, m.Bottom - m.Top,
                        Native.SwpNoActivate);
                else
                    Native.SetWindowPos(h, Native.HwndTopmost, 0, 0, 0, 0,
                        Native.SwpNoMove | Native.SwpNoSize | Native.SwpNoActivate);
                log.Write($"  keep-on-top: window {h} ({r.Left},{r.Top} {r.Right - r.Left}x{r.Bottom - r.Top}) set topmost" +
                          (fillsWorkArea ? $", resized to the monitor {m.Right - m.Left}x{m.Bottom - m.Top}" : ""));
                done.Add(h);
            }
            Native.GetWindowRect(h, out r);
            kept.Add((h, monitor, (long)(r.Right - r.Left) * (r.Bottom - r.Top)));
            return true;
        }, 0);
        KeepSmallerAbove(kept, log);
    }

    /// <summary>
    /// On each monitor, smaller windows must sit above bigger ones (Pinball FX's Dotmatrix over its Backglass): the
    /// order in which they became topmost is otherwise up to the game's start-up. If any pair is the wrong way round,
    /// re-stack that monitor's windows from biggest to smallest (each SetWindowPos puts the window on top).
    /// </summary>
    private static void KeepSmallerAbove(List<(nint Hwnd, nint Monitor, long Area)> kept, Log log)
    {
        foreach (var group in kept.GroupBy(k => k.Monitor))
        {
            var zOrder = group.ToList(); // top first
            var wrong = zOrder.Zip(zOrder.Skip(1)).Any(p => p.First.Area > p.Second.Area);
            if (!wrong) continue;
            var stack = zOrder.OrderByDescending(k => k.Area).ToList();
            foreach (var k in stack)
                Native.SetWindowPos(k.Hwnd, Native.HwndTopmost, 0, 0, 0, 0,
                    Native.SwpNoMove | Native.SwpNoSize | Native.SwpNoActivate);
            log.Write("  keep-on-top: re-stacked, top first: " +
                      string.Join(", ", stack.AsEnumerable().Reverse().Select(k => $"{Title(k.Hwnd)} {k.Hwnd}")));
        }
    }

    private static string Title(nint h)
    {
        var buffer = new char[256];
        var n = Native.GetWindowText(h, buffer, buffer.Length);
        return n > 0 ? $"\"{new string(buffer, 0, n)}\"" : "(untitled)";
    }
}

internal static partial class Native
{
    public const int GwlExStyle = -20, WsExTopmost = 0x8, MonitorDefaultToNull = 0, MonitorInfoPrimary = 1;
    public const uint SwpNoSize = 0x1, SwpNoMove = 0x2, SwpNoActivate = 0x10;
    public static readonly nint HwndTopmost = -1;

    public delegate bool EnumWindowsProc(nint hwnd, nint lParam);
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    public struct MonitorInfo { public int cbSize; public Rect rcMonitor, rcWork; public int dwFlags; }

    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc proc, nint lParam);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] public static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(nint hwnd, char[] text, int maxCount);
    [DllImport("user32.dll")] public static extern nint MonitorFromWindow(nint hwnd, int flags);
    [DllImport("user32.dll")] public static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
}
