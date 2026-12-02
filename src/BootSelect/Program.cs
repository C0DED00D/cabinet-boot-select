using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace BootSelect;

/// <summary>
/// Runs at logon and decides which setup this PC is plugged into, by the primary display's resolution:
/// e.g. 3840x2160 = racing cabinet (start the racing launcher), 1080x1920 (portrait) = AtGames pinball table (Pinball
/// FX on Steam plus AtGamesMouse; a profile's "audioOutput" makes that output the Windows default first). It waits
/// until Windows reports a matching resolution (displays may come up late, or not
/// at all while a TV is off and drops its HDMI connection), needs the same answer a few checks in a row, starts
/// that profile's programs and exits. Profiles: config/boot-select.json (written with defaults on first run).
/// Command line: --dry-run logs the decision without starting anything; --list logs the displays and exits;
/// --set-audio NAME makes the output whose name contains NAME the default and exits; --keep-on-top only runs the
/// profiles' keepOnTop watch (for a game started by hand).
/// Log: runtime/logs/boot-select.log.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        Native.SetProcessDpiAwarenessContext(-4); // physical pixels at 300 % scaling
        var root = FindRoot();
        var log = new Log(Path.Combine(root, "runtime", "logs", "boot-select.log"));
        var dryRun = args.Contains("--dry-run", StringComparer.OrdinalIgnoreCase);

        using var mutex = new Mutex(true, @"Local\RacingBootSelect", out var first);
        if (!first) { log.Write("Already running; exiting."); return 1; }

        if (args.Contains("--list", StringComparer.OrdinalIgnoreCase))
        {
            foreach (var d in Displays.Active()) log.Write($"Display: {d}");
            return 0;
        }

        var setAudio = Array.FindIndex(args, a => a.Equals("--set-audio", StringComparison.OrdinalIgnoreCase));
        if (setAudio >= 0 && setAudio + 1 < args.Length)
        {
            log.Write(DefaultAudio.Set(args[setAudio + 1], TimeSpan.Zero, dryRun));
            return 0;
        }

        Settings settings;
        var settingsFile = Path.Combine(root, "config", "boot-select.json");
        try { settings = Settings.LoadOrCreate(settingsFile); }
        catch (Exception ex) { log.Write($"Settings error in {settingsFile}: {ex.Message}"); return 2; }
        if (args.Contains("--keep-on-top", StringComparer.OrdinalIgnoreCase))
        {
            KeepOnTop.Run(settings.Profiles.SelectMany(p => p.KeepOnTop).Distinct().ToList(), log);
            return 0;
        }
        log.Write($"Start (pid {Environment.ProcessId}){(dryRun ? ", DRY RUN" : "")}; profiles: " +
                  string.Join(", ", settings.Profiles));

        var deadline = settings.TimeoutMinutes > 0 ? DateTime.Now.AddMinutes(settings.TimeoutMinutes) : DateTime.MaxValue;
        Profile? candidate = null;
        var streak = 0;
        var lastSeen = "";
        while (DateTime.Now < deadline)
        {
            var displays = Displays.Active();
            var seen = displays.Count == 0 ? "no active display" : string.Join("; ", displays);
            if (seen != lastSeen) { log.Write($"Displays: {seen}"); lastSeen = seen; }

            var primary = displays.FirstOrDefault(d => d.Primary);
            var match = primary == null ? null
                : settings.Profiles.FirstOrDefault(p => p.Matches(primary.Width, primary.Height));
            streak = match != null && match == candidate ? streak + 1 : match != null ? 1 : 0;
            candidate = match;
            if (candidate != null && streak >= settings.StableChecks)
            {
                log.Write($"Primary display {primary!.Width}x{primary.Height}: profile '{candidate.Name}'");
                if (!string.IsNullOrWhiteSpace(candidate.AudioOutput))
                    log.Write("  " + DefaultAudio.Set(candidate.AudioOutput, TimeSpan.FromSeconds(30), dryRun));
                foreach (var item in candidate.Run) Start(item, root, dryRun, log);
                if (!dryRun && candidate.KeepOnTop.Count > 0) KeepOnTop.Run(candidate.KeepOnTop, log);
                return 0;
            }
            Thread.Sleep(TimeSpan.FromSeconds(settings.PollSeconds));
        }
        log.Write($"Gave up after {settings.TimeoutMinutes} min: no profile matches ({lastSeen}).");
        return 3;
    }

    /// <summary>Starts a program (path relative to the root, or absolute) or opens a URL such as steam://.
    /// Retries a failed start: Smart App Control sometimes blocks our unsigned exes in the first minutes after
    /// boot and lets the same file run a little later (seen 2026-11-12 and 2026-11-13).</summary>
    private static void Start(string item, string root, bool dryRun, Log log)
    {
        const int attempts = 12;
        var retryDelay = TimeSpan.FromSeconds(15);
        var isUrl = item.Contains("://", StringComparison.Ordinal);
        var target = isUrl || Path.IsPathRooted(item) ? item : Path.GetFullPath(Path.Combine(root, item));
        if (dryRun) { log.Write($"  would start {target}"); return; }
        if (!isUrl && !File.Exists(target)) { log.Write($"  MISSING {target}"); return; }
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var psi = new ProcessStartInfo(target) { UseShellExecute = true };
                if (!isUrl) psi.WorkingDirectory = Path.GetDirectoryName(target)!;
                Process.Start(psi);
                log.Write($"  started {target}{(attempt > 1 ? $" (attempt {attempt})" : "")}");
                return;
            }
            catch (Exception ex)
            {
                log.Write($"  FAILED {target} (attempt {attempt}/{attempts}): {ex.Message}");
                if (attempt >= attempts) return;
                Thread.Sleep(retryDelay);
            }
        }
    }

    /// <summary>CABINET_BOOT_ROOT, else the first folder above the exe with config/boot-select.json or
    /// config/boot-select.example.json (the repo folder), else the exe's folder.</summary>
    private static string FindRoot()
    {
        var env = Environment.GetEnvironmentVariable("CABINET_BOOT_ROOT");
        if (!string.IsNullOrWhiteSpace(env)) return Path.GetFullPath(env);
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "config", "boot-select.json")) ||
                File.Exists(Path.Combine(dir.FullName, "config", "boot-select.example.json"))) return dir.FullName;
        return AppContext.BaseDirectory;
    }
}

internal sealed class Profile
{
    public string Name { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>More primary-display sizes for this profile, as "WIDTHxHEIGHT" (e.g. an NVIDIA DSR mode).</summary>
    public List<string> OtherSizes { get; set; } = [];

    public bool Matches(int width, int height) =>
        (Width == width && Height == height) ||
        OtherSizes.Any(s => s.Trim().Equals($"{width}x{height}", StringComparison.OrdinalIgnoreCase));

    public override string ToString() =>
        $"{Name} {Width}x{Height}{string.Concat(OtherSizes.Select(s => "/" + s.Trim()))}";

    /// <summary>Programs (relative to the root or absolute) or URLs, started in order.</summary>
    public List<string> Run { get; set; } = [];
    /// <summary>Optional: part of an audio output's name to make the Windows default before starting (e.g. "LONTIUM").</summary>
    public string? AudioOutput { get; set; }
    /// <summary>Optional: process names (without .exe) whose windows on a non-primary monitor are kept above the
    /// taskbar while the process runs (Pinball FX's backglass window sits under the second monitor's taskbar).</summary>
    public List<string> KeepOnTop { get; set; } = [];
}

internal sealed class Settings
{
    public double PollSeconds { get; set; } = 2;
    /// <summary>Checks in a row that must agree before starting (displays can switch modes during startup).</summary>
    public int StableChecks { get; set; } = 3;
    /// <summary>0 = wait forever (e.g. until the TVs are switched on).</summary>
    public double TimeoutMinutes { get; set; } = 0;
    public List<Profile> Profiles { get; set; } = [];

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
    };

    public static Settings LoadOrCreate(string file)
    {
        if (File.Exists(file)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(file), Json) ?? new();
        var s = new Settings
        {
            Profiles =
            [
                new() { Name = "racing", Width = 3840, Height = 2160,
                        Run = [@"C:\path\to\racing-launcher\src\Launcher.App\bin\Release\net10.0-windows\RacingLauncher.exe"] },
                new() { Name = "pinball", Width = 1080, Height = 1920, AudioOutput = "LONTIUM",
                        KeepOnTop = ["PinballFX-Win64-Shipping"],
                        Run = ["steam://rungameid/2328760", @"src\AtGamesMouse\bin\Debug\net10.0-windows\AtGamesMouse.exe"] },
            ],
        };
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, JsonSerializer.Serialize(s, Json));
        return s;
    }
}

internal sealed record Display(string Name, int Width, int Height, int Hz, bool Primary)
{
    public override string ToString() => $"{Name} {Width}x{Height}@{Hz}{(Primary ? " primary" : "")}";
}

internal static class Displays
{
    public static List<Display> Active()
    {
        var list = new List<Display>();
        for (var i = 0; ; i++)
        {
            var dev = new Native.DisplayDevice { cb = Marshal.SizeOf<Native.DisplayDevice>() };
            if (!Native.EnumDisplayDevices(null, i, ref dev, 0)) break;
            if ((dev.StateFlags & Native.AttachedToDesktop) == 0) continue;
            var mode = new Native.DevMode { dmSize = (short)Marshal.SizeOf<Native.DevMode>() };
            if (!Native.EnumDisplaySettings(dev.DeviceName, Native.EnumCurrentSettings, ref mode)) continue;
            list.Add(new Display(dev.DeviceName, mode.dmPelsWidth, mode.dmPelsHeight, mode.dmDisplayFrequency,
                (dev.StateFlags & Native.PrimaryDevice) != 0));
        }
        return list;
    }
}

internal sealed class Log(string file)
{
    public void Write(string line)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch (IOException) { }
    }
}

internal static partial class Native
{
    public const int AttachedToDesktop = 0x1, PrimaryDevice = 0x4, EnumCurrentSettings = -1;

    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(nint value);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DisplayDevice
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields;
        public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool EnumDisplayDevices(string? device, int index, ref DisplayDevice info, int flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool EnumDisplaySettings(string device, int mode, ref DevMode info);
}
