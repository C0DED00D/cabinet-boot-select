using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace BootSelect;

/// <summary>
/// Makes an audio output the Windows default (Settings > System > Sound > Output), for all roles, through the
/// undocumented IPolicyConfig interface that the Sound control panel itself uses. Profiles name the output by part
/// of its name (e.g. "LONTIUM" = the pinball table's HDMI audio).
/// </summary>
internal static class DefaultAudio
{
    const string RenderKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render";
    const string FriendlyName = "{a45c254e-df1c-4efd-8020-67d146a850e0},2";

    /// <summary>Active outputs: MMDevice id ("{0.0.0.00000000}.{guid}") and name.</summary>
    public static List<(string Id, string Name)> Outputs()
    {
        var list = new List<(string, string)>();
        using var root = Registry.LocalMachine.OpenSubKey(RenderKey);
        if (root == null) return list;
        foreach (var guid in root.GetSubKeyNames())
        {
            using var dev = root.OpenSubKey(guid);
            if (dev?.GetValue("DeviceState") is not int state || state != 1) continue; // 1 = active
            using var props = dev.OpenSubKey("Properties");
            if (props?.GetValue(FriendlyName) is string name) list.Add(("{0.0.0.00000000}." + guid, name));
        }
        return list;
    }

    /// <summary>
    /// Waits up to <paramref name="wait"/> for an active output whose name contains <paramref name="nameMatch"/>
    /// (HDMI audio appears a little after the display), then makes it the default. Returns a log line; never throws.
    /// </summary>
    public static string Set(string nameMatch, TimeSpan wait, bool dryRun)
    {
        try
        {
            var until = DateTime.Now + wait;
            (string Id, string Name) match;
            while (true)
            {
                match = Outputs().FirstOrDefault(o => o.Name.Contains(nameMatch, StringComparison.OrdinalIgnoreCase));
                if (match.Id != null || DateTime.Now >= until) break;
                Thread.Sleep(1000);
            }
            if (match.Id == null)
                return $"no audio output named like \"{nameMatch}\" (have: {string.Join(", ", Outputs().Select(o => o.Name))})";
            if (dryRun) return $"would set default audio output: {match.Name}";

            var config = (IPolicyConfig)new PolicyConfigClient();
            try
            {
                var results = new List<int>();
                for (var role = 0; role < 3; role++) results.Add(config.SetDefaultEndpoint(match.Id, role)); // console, multimedia, communications
                return results.All(hr => hr == 0)
                    ? $"default audio output: {match.Name}"
                    : $"setting default audio output {match.Name} failed ({string.Join("/", results.Select(hr => $"0x{hr:X8}"))})";
            }
            finally { Marshal.ReleaseComObject(config); }
        }
        catch (Exception ex) { return $"setting default audio output failed: {ex.Message}"; }
    }

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    class PolicyConfigClient { }

    // Vtable order matters; only SetDefaultEndpoint is called.
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat();
        [PreserveSig] int GetDeviceFormat();
        [PreserveSig] int ResetDeviceFormat();
        [PreserveSig] int SetDeviceFormat();
        [PreserveSig] int GetProcessingPeriod();
        [PreserveSig] int SetProcessingPeriod();
        [PreserveSig] int GetShareMode();
        [PreserveSig] int SetShareMode();
        [PreserveSig] int GetPropertyValue();
        [PreserveSig] int SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
        [PreserveSig] int SetEndpointVisibility();
    }
}
