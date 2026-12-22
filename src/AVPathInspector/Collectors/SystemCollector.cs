using System.Diagnostics;
using System.Management;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AVPathInspector.Collectors;

/// <summary>
/// Non-audio-API data: services, processes, PnP devices + drivers, GPUs, monitors (EDID via WMI),
/// registry settings, privacy consent, codec/spatial-audio packages. Safe to run off the UI thread.
/// </summary>
internal static class SystemCollector
{
    // ------------------------------------------------------------------ helpers

    internal static List<ManagementBaseObject> Wmi(string scope, string query, List<string> warnings)
    {
        var list = new List<ManagementBaseObject>();
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, query);
            foreach (var o in searcher.Get()) list.Add(o);
        }
        catch (Exception ex) { warnings.Add($"WMI query failed ({query}): {ex.Message}"); }
        return list;
    }

    static object? P(ManagementBaseObject o, string name)
    {
        try { return o[name]; } catch { return null; }
    }

    internal static string? S(ManagementBaseObject o, string name) => P(o, name)?.ToString();
    static int I(ManagementBaseObject o, string name) { try { return Convert.ToInt32(P(o, name) ?? 0); } catch { return 0; } }

    static string? CimDate(object? v)
    {
        if (v is not string s || s.Length < 8) return null;
        try { return ManagementDateTimeConverter.ToDateTime(s).ToString("yyyy-MM-dd"); }
        catch { return s[..4] + "-" + s[4..6] + "-" + s[6..8]; }
    }

    static object? Reg(RegistryKey root, string path, string name)
    {
        try { using var k = root.OpenSubKey(path); return k?.GetValue(name); } catch { return null; }
    }

    static string? Edid(object? v) => v is ushort[] a ? new string(a.Where(c => c != 0).Select(c => (char)c).ToArray()).Trim() : null;

    // ------------------------------------------------------------------ public

    public static Dictionary<string, object?> Collect(List<string> warnings)
    {
        var d = new Dictionary<string, object?>
        {
            ["services"] = Services(warnings),
            ["processes"] = Processes(),
            ["pnp"] = Pnp(warnings),
            ["gpus"] = Gpus(warnings),
            ["monitors"] = Monitors(warnings),
            ["settings"] = Settings(),
            ["privacy"] = new Dictionary<string, object?> { ["webcam"] = Consent("webcam"), ["microphone"] = Consent("microphone") },
            ["codecs"] = Packages(),
            ["gpuPrefs"] = GpuPrefs(),
            ["audioFx"] = EffectsCollector.Collect(warnings),
        };
        var os = Wmi(@"root\cimv2", "SELECT Caption, Version, BuildNumber FROM Win32_OperatingSystem", warnings).FirstOrDefault();
        bool admin = false;
        try { admin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); } catch { }
        d["meta"] = new Dictionary<string, object?>
        {
            ["computer"] = Environment.MachineName,
            ["os"] = os != null ? S(os, "Caption") : "Windows",
            ["version"] = os != null ? S(os, "Version") : "",
            ["build"] = os != null ? S(os, "BuildNumber") : "",
            ["collected"] = DateTime.Now.ToString("s"),
            ["isAdmin"] = admin,
            ["psVersion"] = null,
            ["host"] = $"AVPathInspector {typeof(SystemCollector).Assembly.GetName().Version?.ToString(3)} on .NET {Environment.Version}",
            ["nativeOk"] = true,
        };
        return d;
    }

    static readonly string[] ServiceNames = { "Audiosrv", "AudioEndpointBuilder", "FrameServer", "FrameServerMonitor", "camsvc", "BthAvctpSvc" };

    static List<object> Services(List<string> warnings)
    {
        var all = Wmi(@"root\cimv2", "SELECT Name, DisplayName, State, StartMode, ProcessId FROM Win32_Service WHERE " +
                      string.Join(" OR ", ServiceNames.Select(n => $"Name='{n}'")), warnings);
        return ServiceNames.Select(n =>
        {
            var s = all.FirstOrDefault(x => string.Equals(S(x, "Name"), n, StringComparison.OrdinalIgnoreCase));
            return (object)(s == null
                ? new Dictionary<string, object?> { ["Name"] = n, ["DisplayName"] = n, ["State"] = "NotInstalled", ["StartMode"] = "", ["ProcessId"] = 0 }
                : new Dictionary<string, object?> { ["Name"] = S(s, "Name"), ["DisplayName"] = S(s, "DisplayName"), ["State"] = S(s, "State"), ["StartMode"] = S(s, "StartMode"), ["ProcessId"] = I(s, "ProcessId") });
        }).ToList();
    }

    public static List<object> Processes()
    {
        return new[] { "audiodg", "dwm" }.Select(n =>
        {
            var p = Process.GetProcessesByName(n).FirstOrDefault();
            if (p == null) return (object)new Dictionary<string, object?> { ["Name"] = n, ["Running"] = false, ["Id"] = 0, ["WorkingSetMB"] = null };
            double? ws = null;
            try { ws = Math.Round(p.WorkingSet64 / 1048576.0, 1); } catch { }
            return new Dictionary<string, object?> { ["Name"] = n, ["Running"] = true, ["Id"] = p.Id, ["WorkingSetMB"] = ws };
        }).ToList();
    }

    static readonly string[] Classes = { "MEDIA", "Camera", "Image", "Display", "Monitor" };

    static List<object> Pnp(List<string> warnings)
    {
        var ents = Wmi(@"root\cimv2", "SELECT Name, DeviceID, PNPClass, Status, ConfigManagerErrorCode, Manufacturer, Service FROM Win32_PnPEntity WHERE " +
                       string.Join(" OR ", Classes.Select(c => $"PNPClass='{c}'")), warnings);
        var drivers = new Dictionary<string, ManagementBaseObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var dr in Wmi(@"root\cimv2", "SELECT DeviceID, DriverVersion, DriverDate, DriverProviderName, InfName, IsSigned, Signer FROM Win32_PnPSignedDriver WHERE " +
                               string.Join(" OR ", Classes.Select(c => $"DeviceClass='{c.ToUpperInvariant()}'")), warnings))
        {
            var id = S(dr, "DeviceID");
            if (id != null) drivers[id] = dr;
        }
        return ents.Select(e =>
        {
            var id = S(e, "DeviceID") ?? "";
            drivers.TryGetValue(id, out var dr);
            return (object)new Dictionary<string, object?>
            {
                ["Name"] = S(e, "Name"), ["DeviceID"] = id, ["PNPClass"] = S(e, "PNPClass"), ["Status"] = S(e, "Status"),
                ["ErrorCode"] = I(e, "ConfigManagerErrorCode"), ["Manufacturer"] = S(e, "Manufacturer"), ["Service"] = S(e, "Service"),
                ["DriverVersion"] = dr != null ? S(dr, "DriverVersion") : null,
                ["DriverDate"] = dr != null ? CimDate(P(dr, "DriverDate")) : null,
                ["DriverProvider"] = dr != null ? S(dr, "DriverProviderName") : null,
                ["InfName"] = dr != null ? S(dr, "InfName") : null,
                ["IsSigned"] = dr != null ? P(dr, "IsSigned") as bool? : null,
                ["Signer"] = dr != null ? S(dr, "Signer") : null,
            };
        }).ToList();
    }

    static List<object> Gpus(List<string> warnings)
    {
        var vram = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            foreach (var sub in cls?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                try
                {
                    using var k = cls!.OpenSubKey(sub);
                    if (k?.GetValue("DriverDesc") is not string desc) continue;
                    object? mem = k.GetValue("HardwareInformation.qwMemorySize") ?? k.GetValue("HardwareInformation.MemorySize");
                    double bytes = mem switch
                    {
                        long l => l, int i => (uint)i, byte[] b when b.Length >= 8 => BitConverter.ToUInt64(b), byte[] b when b.Length >= 4 => BitConverter.ToUInt32(b), _ => 0
                    };
                    if (bytes > 0) vram[desc] = Math.Round(bytes / 1073741824.0, 1);
                }
                catch { }
            }
        }
        catch { }

        return Wmi(@"root\cimv2", "SELECT * FROM Win32_VideoController", warnings).Select(g =>
        {
            var name = S(g, "Name") ?? "";
            double? mem = vram.TryGetValue(name, out var v) ? v : null;
            if (mem == null && P(g, "AdapterRAM") is uint ram && ram > 0) mem = Math.Round(ram / 1073741824.0, 1);
            var h = P(g, "CurrentHorizontalResolution");
            return (object)new Dictionary<string, object?>
            {
                ["Name"] = name, ["Status"] = S(g, "Status"), ["ErrorCode"] = I(g, "ConfigManagerErrorCode"),
                ["DriverVersion"] = S(g, "DriverVersion"), ["DriverDate"] = CimDate(P(g, "DriverDate")),
                ["VideoProcessor"] = S(g, "VideoProcessor"), ["AdapterCompatibility"] = S(g, "AdapterCompatibility"), ["MemoryGB"] = mem,
                ["PNPDeviceID"] = S(g, "PNPDeviceID"),
                ["CurrentRes"] = h != null ? $"{h} x {P(g, "CurrentVerticalResolution")}" : null,
                ["CurrentRefresh"] = P(g, "CurrentRefreshRate"), ["CurrentBpp"] = P(g, "CurrentBitsPerPixel"),
            };
        }).ToList();
    }

    static readonly Dictionary<long, string> Tech = new()
    {
        [-2] = "Uninitialized", [-1] = "Other", [0] = "VGA (HD15)", [1] = "S-Video", [2] = "Composite", [3] = "Component", [4] = "DVI", [5] = "HDMI",
        [6] = "LVDS (internal)", [8] = "D-Jpn", [9] = "SDI", [10] = "DisplayPort (external)", [11] = "DisplayPort (embedded / eDP)", [12] = "UDI (external)",
        [13] = "UDI (embedded)", [14] = "SDTV dongle", [15] = "Miracast (wireless)", [16] = "Indirect wired", [17] = "Indirect virtual", [18] = "DisplayPort (USB tunnel)",
        [0x80000000L] = "Internal",
    };

    static List<object> Monitors(List<string> warnings)
    {
        var conn = Wmi(@"root\wmi", "SELECT InstanceName, VideoOutputTechnology FROM WmiMonitorConnectionParams", warnings)
            .ToDictionary(x => S(x, "InstanceName") ?? "", x => P(x, "VideoOutputTechnology"));
        var basic = Wmi(@"root\wmi", "SELECT InstanceName, MaxHorizontalImageSize, MaxVerticalImageSize FROM WmiMonitorBasicDisplayParams", warnings)
            .ToDictionary(x => S(x, "InstanceName") ?? "", x => x);
        return Wmi(@"root\wmi", "SELECT * FROM WmiMonitorID", warnings).Select(m =>
        {
            var inst = S(m, "InstanceName") ?? "";
            string? tech = null;
            if (conn.TryGetValue(inst, out var t) && t != null)
            {
                long tv = Convert.ToInt64(t);
                tech = Tech.TryGetValue(tv, out var tn) ? tn : $"Type {tv}";
            }
            basic.TryGetValue(inst, out var b);
            return (object)new Dictionary<string, object?>
            {
                ["InstanceName"] = inst, ["Name"] = Edid(P(m, "UserFriendlyName")), ["Manufacturer"] = Edid(P(m, "ManufacturerName")),
                ["Serial"] = Edid(P(m, "SerialNumberID")), ["Year"] = P(m, "YearOfManufacture"), ["Connection"] = tech,
                ["WidthCm"] = b != null ? I(b, "MaxHorizontalImageSize") : null, ["HeightCm"] = b != null ? I(b, "MaxVerticalImageSize") : null,
            };
        }).ToList();
    }

    static Dictionary<string, object?> Settings()
    {
        const string gd = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
        const string mm = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
        var hklm = Registry.LocalMachine; var hkcu = Registry.CurrentUser;
        object? nti = Reg(hklm, mm, "NetworkThrottlingIndex");
        var sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        return new Dictionary<string, object?>
        {
            ["HwSchMode"] = Reg(hklm, gd, "HwSchMode"),
            ["TdrDelay"] = Reg(hklm, gd, "TdrDelay"),
            ["OverlayTestMode"] = Reg(hklm, @"SOFTWARE\Microsoft\Windows\Dwm", "OverlayTestMode"),
            ["SystemResponsiveness"] = Reg(hklm, mm, "SystemResponsiveness"),
            ["NetworkThrottlingIndex"] = nti is int i ? unchecked((uint)i) : nti,
            ["ProAudioPriority"] = Reg(hklm, mm + @"\Tasks\Pro Audio", "Priority"),
            ["UserDuckingPreference"] = Reg(hkcu, @"Software\Microsoft\Multimedia\Audio", "UserDuckingPreference"),
            ["MonoAudio"] = Reg(hkcu, @"Software\Microsoft\Multimedia\Audio", "AccessibilityMonoMixState"),
            ["AutoGameModeEnabled"] = Reg(hkcu, @"Software\Microsoft\GameBar", "AutoGameModeEnabled"),
            ["DirectXGlobal"] = Reg(hkcu, @"Software\Microsoft\DirectX\UserGpuPreferences", "DirectXUserGlobalSettings"),
            ["mfplat"] = File.Exists(Path.Combine(sys32, "mfplat.dll")),
            ["mfcore"] = File.Exists(Path.Combine(sys32, "mfcore.dll")),
        };
    }

    static Dictionary<string, object?> Consent(string cap)
    {
        string bas = $@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\{cap}";
        var apps = new List<(Dictionary<string, object?> App, long T, bool InUse)>();
        foreach (var (path, packaged) in new[] { (bas, true), (bas + @"\NonPackaged", false) })
        {
            try
            {
                using var root = Registry.CurrentUser.OpenSubKey(path);
                if (root == null) continue;
                foreach (var name in root.GetSubKeyNames())
                {
                    if (name == "NonPackaged") continue;
                    using var k = root.OpenSubKey(name);
                    if (k == null) continue;
                    long start = k.GetValue("LastUsedTimeStart") is long a ? a : 0;
                    long stop = k.GetValue("LastUsedTimeStop") is long b ? b : 0;
                    bool inUse = start > 0 && (stop == 0 || stop < start);
                    string? last = null;
                    if (start > 0) { try { last = DateTime.FromFileTime(start).ToString("s"); } catch { } }
                    apps.Add((new Dictionary<string, object?>
                    {
                        ["App"] = name.Replace('#', '\\'), ["Packaged"] = packaged, ["Value"] = k.GetValue("Value") as string,
                        ["LastUsed"] = last, ["InUse"] = inUse,
                    }, start, inUse));
                }
            }
            catch { }
        }
        return new Dictionary<string, object?>
        {
            ["System"] = Reg(Registry.LocalMachine, bas, "Value"),
            ["User"] = Reg(Registry.CurrentUser, bas, "Value"),
            ["NonPackaged"] = Reg(Registry.CurrentUser, bas + @"\NonPackaged", "Value"),
            ["Policy"] = Reg(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\AppPrivacy", cap == "webcam" ? "LetAppsAccessCamera" : "LetAppsAccessMicrophone"),
            ["Apps"] = apps.OrderByDescending(x => x.InUse).ThenByDescending(x => x.T).Take(25).Select(x => (object)x.App).ToList(),
        };
    }

    static readonly Regex PackageRx = new(@"^(Microsoft\.(HEVC|AV1|VP9|HEIF|WebMedia|WebpImage|RawImage|MPEG2|DolbyAudio)|DolbyLaboratories\.|DTSInc\.)", RegexOptions.IgnoreCase);

    /// <summary>Installed codec / spatial-audio packages for the current user (from the AppModel repository).</summary>
    static List<object> Packages()
    {
        var found = new Dictionary<string, Version>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
            foreach (var full in k?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                var parts = full.Split('_');
                if (parts.Length < 2 || !PackageRx.IsMatch(parts[0]) || !Version.TryParse(parts[1], out var ver)) continue;
                if (!found.TryGetValue(parts[0], out var old) || ver > old) found[parts[0]] = ver;
            }
        }
        catch { }
        return found.OrderBy(x => x.Key).Select(x => (object)new Dictionary<string, object?> { ["Name"] = x.Key, ["Version"] = x.Value.ToString() }).ToList();
    }

    static List<object> GpuPrefs()
    {
        var list = new List<object>();
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
            foreach (var name in k?.GetValueNames() ?? Array.Empty<string>())
            {
                if (string.IsNullOrEmpty(name) || name == "DirectXUserGlobalSettings") continue;
                var m = Regex.Match(k!.GetValue(name)?.ToString() ?? "", @"GpuPreference=(\d+)");
                list.Add(new Dictionary<string, object?> { ["App"] = name, ["Pref"] = m.Success ? int.Parse(m.Groups[1].Value) : null });
            }
        }
        catch { }
        return list;
    }
}
