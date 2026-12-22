using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AVPathInspector.Collectors;

/// <summary>
/// Things that process or redirect audio between the apps and the hardware: the audio effects (APOs)
/// registered on each endpoint, Equalizer APO's setup, "Listen to this device", and audio software
/// that is running. Reads the registry and the process list only, so it works without admin rights.
/// Safe to run off the UI thread.
/// </summary>
internal static class EffectsCollector
{
    const string MMDevices = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio";
    const string FxKeys = "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d}";    // PKEY_FX_* and PKEY_CompositeFX_*
    const string ModeKeys = "{d3993a3f-99c2-4402-b5ec-a92a0367664b}";  // signal processing modes per slot
    const string ListenKeys = "{24dbb0fc-9311-4b3d-9cf0-18ff155639d4}"; // "Listen to this device" (capture)
    const string EqualizerApoKey = @"SOFTWARE\EqualizerAPO";

    /// <summary>
    /// Property ids of the effect slots. LFX/GFX are the pre-Windows 8.1 names for the pre-mix and post-mix
    /// slots; SFX (stream), MFX (mode) and EFX (endpoint) replaced them. "Composite" keys hold several
    /// APOs per slot (Windows 10 1803+). Keyword-detector slots only exist on capture endpoints.
    /// </summary>
    static readonly (int Pid, string Slot, string Set)[] Slots =
    {
        (1, "LFX", "legacy"), (2, "GFX", "legacy"), (5, "SFX", "legacy"), (6, "MFX", "legacy"), (7, "EFX", "legacy"),
        (8, "SFX", "keyword"), (9, "MFX", "keyword"), (10, "EFX", "keyword"),
        (11, "SFX", "offload"), (12, "MFX", "offload"),
        (13, "SFX", "composite"), (14, "MFX", "composite"), (15, "EFX", "composite"),
        (16, "SFX", "compositeKeyword"), (17, "MFX", "compositeKeyword"), (18, "EFX", "compositeKeyword"),
        (19, "SFX", "compositeOffload"), (20, "MFX", "compositeOffload"),
    };

    static readonly (int Pid, string Slot)[] Modes = { (5, "SFX"), (6, "MFX"), (7, "EFX"), (11, "SFX offload"), (12, "MFX offload") };

    static readonly Regex GuidRx = new(@"\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}");
    const string NullGuid = "{00000000-0000-0000-0000-000000000000}";

    public static Dictionary<string, object?> Collect(List<string> warnings)
    {
        var apos = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var endpoints = new Dictionary<string, object?>();
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(MMDevices);
            foreach (var flow in new[] { "Render", "Capture" })
            {
                using var flowKey = root?.OpenSubKey(flow);
                foreach (var guid in flowKey?.GetSubKeyNames() ?? Array.Empty<string>())
                {
                    try
                    {
                        using var ek = flowKey!.OpenSubKey(guid);
                        var e = ek == null ? null : ReadEndpoint(ek, flow == "Render", apos);
                        if (e != null) endpoints[guid.ToLowerInvariant()] = e;
                    }
                    catch (Exception ex) { warnings.Add($"Audio effects of endpoint {guid}: {ex.Message}"); }
                }
            }
        }
        catch (Exception ex) { warnings.Add("Audio effects: " + ex.Message); }

        return new Dictionary<string, object?>
        {
            ["endpoints"] = endpoints,
            ["apos"] = apos,
            ["equalizerApo"] = EqualizerApo(warnings),
            ["software"] = Software(warnings),
        };
    }

    // ------------------------------------------------------------------ per endpoint

    static Dictionary<string, object?>? ReadEndpoint(RegistryKey ek, bool render, Dictionary<string, object?> apos)
    {
        var d = new Dictionary<string, object?>();
        using (var fx = ek.OpenSubKey("FxProperties"))
        {
            if (fx != null)
            {
                var slots = new List<object>();
                foreach (var (pid, slot, set) in Slots)
                {
                    var ids = Clsids(fx.GetValue($"{FxKeys},{pid}"));
                    if (ids.Count == 0) continue;
                    foreach (var id in ids) Resolve(id, apos);
                    slots.Add(new Dictionary<string, object?> { ["slot"] = slot, ["set"] = set, ["clsids"] = ids });
                }
                if (slots.Count > 0) d["slots"] = slots;

                var modes = new Dictionary<string, object?>();
                foreach (var (pid, slot) in Modes)
                {
                    var ids = Clsids(fx.GetValue($"{ModeKeys},{pid}"));
                    if (ids.Count > 0) modes[slot] = ids;
                }
                if (modes.Count > 0) d["modes"] = modes;
            }
        }

        if (!render)
        {
            using var props = ek.OpenSubKey("Properties");
            // Stored as a serialized PROPVARIANT: VT (VT_BOOL = 11) in the first bytes, the value at offset 8.
            if (props?.GetValue($"{ListenKeys},1") is byte[] b && b.Length >= 10 && b[0] == 11)
            {
                d["listen"] = b[8] != 0 || b[9] != 0;
                d["listenTarget"] = props.GetValue($"{ListenKeys},0") as string;
            }
        }
        return d.Count > 0 ? d : null;
    }

    static List<string> Clsids(object? value)
    {
        var text = value switch { string s => s, string[] a => string.Join(" ", a), _ => null };
        if (text == null) return new();
        return GuidRx.Matches(text).Select(m => m.Value.ToUpperInvariant()).Where(g => g != NullGuid).Distinct().ToList();
    }

    /// <summary>Name, DLL and publisher of an effect, from its COM registration and the DLL's version info.</summary>
    static void Resolve(string clsid, Dictionary<string, object?> apos)
    {
        if (apos.ContainsKey(clsid)) return;
        string? className = null, apoName = null, dll = null, company = null, product = null, version = null;
        try
        {
            using var k = Registry.ClassesRoot.OpenSubKey($@"CLSID\{clsid}");
            className = k?.GetValue("") as string;
            using var server = k?.OpenSubKey("InprocServer32");
            dll = server?.GetValue("") as string;
        }
        catch { }
        try
        {
            using var a = Registry.ClassesRoot.OpenSubKey($@"AudioEngine\AudioProcessingObjects\{clsid}");
            apoName = a?.GetValue("FriendlyName") as string;
        }
        catch { }
        if (!string.IsNullOrWhiteSpace(dll))
        {
            dll = Environment.ExpandEnvironmentVariables(dll.Trim('"'));
            if (!Path.IsPathRooted(dll)) dll = Path.Combine(Environment.SystemDirectory, dll);
            try
            {
                if (File.Exists(dll))
                {
                    var vi = FileVersionInfo.GetVersionInfo(dll);
                    company = Blank(vi.CompanyName); product = Blank(vi.ProductName); version = Blank(vi.FileVersion);
                }
            }
            catch { }
        }
        apos[clsid] = new Dictionary<string, object?>
        {
            ["name"] = Blank(apoName) ?? Blank(className), ["className"] = Blank(className), ["dll"] = dll,
            ["company"] = company, ["product"] = product, ["version"] = version,
        };
    }

    static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    // ------------------------------------------------------------------ Equalizer APO

    static Dictionary<string, object?>? EqualizerApo(List<string> warnings)
    {
        using var k = Registry.LocalMachine.OpenSubKey(EqualizerApoKey);
        if (k == null) return null;
        var install = k.GetValue("InstallPath") as string;
        var config = k.GetValue("ConfigPath") as string ?? (install != null ? Path.Combine(install, "config") : null);
        string? version = null;
        try
        {
            var dll = install != null ? Path.Combine(install, "EqualizerAPO.dll") : null;
            if (dll != null && File.Exists(dll)) version = Blank(FileVersionInfo.GetVersionInfo(dll).FileVersion);
        }
        catch { }

        // Configurator's "Child APOs" subkey has one key per endpoint that Equalizer APO was installed on.
        List<string> devices;
        using (var c = k.OpenSubKey("Child APOs"))
            devices = (c?.GetSubKeyNames() ?? Array.Empty<string>()).Select(n => n.ToLowerInvariant()).ToList();

        var lines = new List<object>();
        string? error = null;
        if (config != null)
        {
            try { ReadConfig(config, "config.txt", lines, 0); }
            catch (Exception ex) { error = ex.Message; warnings.Add("Equalizer APO config: " + ex.Message); }
        }
        return new Dictionary<string, object?>
        {
            ["installPath"] = install, ["configPath"] = config, ["version"] = version,
            ["devices"] = devices, ["config"] = lines, ["configError"] = error,
        };
    }

    const int MaxConfigLines = 200;

    /// <summary>Command lines of config.txt and the files it includes (comments and blank lines dropped).</summary>
    static void ReadConfig(string dir, string file, List<object> lines, int depth)
    {
        var path = Path.IsPathRooted(file) ? file : Path.Combine(dir, file);
        if (!File.Exists(path)) { lines.Add(Line(file, "Missing", "file not found")); return; }
        foreach (var raw in File.ReadLines(path))
        {
            if (lines.Count >= MaxConfigLines) return;
            var t = raw.Trim();
            if (t.Length == 0 || t.StartsWith('#')) continue;
            int colon = t.IndexOf(':');
            string cmd = colon > 0 ? t[..colon].Trim() : t, args = colon > 0 ? t[(colon + 1)..].Trim() : "";
            lines.Add(Line(Path.GetFileName(path), cmd, args.Length > 200 ? args[..200] + "…" : args));
            if (cmd.Equals("Include", StringComparison.OrdinalIgnoreCase) && depth < 3)
                foreach (var inc in args.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    ReadConfig(Path.GetDirectoryName(path)!, inc, lines, depth + 1);
        }
    }

    static Dictionary<string, object?> Line(string file, string cmd, string args) => new() { ["file"] = file, ["cmd"] = cmd, ["args"] = args };

    // ------------------------------------------------------------------ running software

    /// <summary>
    /// Programs that process audio or route it through virtual devices. Matched against process names and
    /// service names. Kinds: "apo" = effects inside the audio engine, "router" = mixes or re-routes
    /// audio between devices, "virtual" = provides a virtual playback device, "eq" = a front end only.
    /// </summary>
    static readonly (Regex Rx, string Product, string Kind)[] KnownSoftware =
    {
        (new(@"^peace$", RegexOptions.IgnoreCase), "Peace (Equalizer APO interface)", "eq"),
        (new(@"^voicemeeter", RegexOptions.IgnoreCase), "Voicemeeter", "router"),
        (new(@"^steelseries(sonar|gg)", RegexOptions.IgnoreCase), "SteelSeries Sonar", "router"),
        (new(@"^wavelink", RegexOptions.IgnoreCase), "Elgato Wave Link", "router"),
        (new(@"^audiorelay", RegexOptions.IgnoreCase), "AudioRelay", "router"),
        (new(@"^fxsound", RegexOptions.IgnoreCase), "FxSound", "virtual"),
        (new(@"^boom ?3d", RegexOptions.IgnoreCase), "Boom 3D", "virtual"),
        (new(@"^nvidia broadcast", RegexOptions.IgnoreCase), "NVIDIA Broadcast", "virtual"),
        (new(@"^krisp", RegexOptions.IgnoreCase), "Krisp", "virtual"),
        (new(@"^(thx|razer.*thx)", RegexOptions.IgnoreCase), "THX Spatial Audio", "virtual"),
        (new(@"^nahimic", RegexOptions.IgnoreCase), "Nahimic", "apo"),
        (new(@"^rtkaud(u)?service|^RtkAudioUniversalService$", RegexOptions.IgnoreCase), "Realtek Audio Universal Service", "apo"),
        (new(@"^dolbydax", RegexOptions.IgnoreCase), "Dolby DAX", "apo"),
        (new(@"^waves(sys)?svc|^maxxaudio", RegexOptions.IgnoreCase), "Waves MaxxAudio", "apo"),
        (new(@"^sonicstudio", RegexOptions.IgnoreCase), "ASUS Sonic Studio", "apo"),
        (new(@"^dts(ux|apo|sound)", RegexOptions.IgnoreCase), "DTS Sound", "apo"),
    };

    static List<object> Software(List<string> warnings)
    {
        var found = new Dictionary<string, Dictionary<string, object?>>();
        void Add(string product, string kind, string source, string name, string state)
        {
            if (!found.TryGetValue(product, out var e))
                found[product] = e = new Dictionary<string, object?> { ["product"] = product, ["kind"] = kind, ["running"] = false, ["items"] = new List<string>() };
            ((List<string>)e["items"]!).Add($"{source} {name} ({state})");
            if (state == "Running") e["running"] = true;
        }

        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                string name;
                try { name = p.ProcessName; } catch { continue; }
                foreach (var (rx, product, kind) in KnownSoftware)
                    if (rx.IsMatch(name)) { Add(product, kind, "process", name, "Running"); break; }
            }
        }
        foreach (var s in SystemCollector.Wmi(@"root\cimv2", "SELECT Name, State FROM Win32_Service", warnings))
        {
            var name = SystemCollector.S(s, "Name") ?? "";
            foreach (var (rx, product, kind) in KnownSoftware)
                if (rx.IsMatch(name)) { Add(product, kind, "service", name, SystemCollector.S(s, "State") ?? "?"); break; }
        }
        return found.Values.Select(v =>
        {
            v["items"] = ((List<string>)v["items"]!).Distinct().ToList();
            return (object)v;
        }).ToList();
    }
}
