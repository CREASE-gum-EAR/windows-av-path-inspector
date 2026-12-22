using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;
using Windows.Win32.Media.Audio.Endpoints;
using Windows.Win32.System.Com;
using Windows.Win32.System.Com.StructuredStorage;
using Windows.Win32.System.Variant;
using Windows.Win32.UI.Shell.PropertiesSystem;
using Windows.Win32.Devices.Properties;

namespace AVPathInspector.Collectors;

/// <summary>PROPERTYKEY with our own layout (identical to the Win32 one); passed by pointer cast.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PropKey
{
    public Guid FmtId;
    public uint Pid;
    public PropKey(Guid fmtId, uint pid) { FmtId = fmtId; Pid = pid; }
}

/// <summary>
/// Minimal PROPVARIANT view (64-bit layout). Reading the value through our own layout avoids
/// depending on the union member names CsWin32 generates; the memory is still cleared with
/// PropVariantClear.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct PropVar
{
    [FieldOffset(0)] public ushort Vt;
    [FieldOffset(8)] public nint Ptr;
    [FieldOffset(8)] public uint U32;
    [FieldOffset(16)] public nint BlobPtr;   // VT_BLOB: cbSize at 8, pBlobData at 16 on 64-bit
}

/// <summary>
/// Everything Core Audio: endpoints, formats, volume, sessions, spatial sound, format probes,
/// and live per-channel peak meters. All calls go through CsWin32-generated COM structs.
/// Must be created and used on the UI (STA) thread.
/// </summary>
internal sealed unsafe class AudioCollector : IDisposable
{
    static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    static readonly Guid IID_IMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
    static readonly Guid IID_IAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    static readonly Guid IID_IAudioMeterInformation = new("C02216F6-8C67-4B5B-9D00-D008E73E0064");
    static readonly Guid IID_IAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    static readonly Guid IID_IAudioSessionControl2 = new("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D");
    static readonly Guid IID_ISimpleAudioVolume = new("87CE5498-68D6-44E5-9215-6F7AB9ED8D59");
    static readonly Guid IID_ISpatialAudioClient = new("BBF8E066-AAAA-49BE-9A4D-FD2A858EA27F");
    static readonly Guid IID_ISpatialAudioObjectRenderStream = new("BAB5F473-B423-477B-85F5-B5A332A04153");

    static readonly Guid PKEY_Device = new("a45c254e-df1c-4efd-8020-67d146a850e0");            // 2 desc, 14 friendly name
    static readonly Guid PKEY_DeviceInterface = new("026e516e-b814-414b-83cd-856d6fef4822");   // 2 interface name
    static readonly Guid PKEY_AudioEndpoint = new("1da5d803-d492-4edd-8c23-e0c0ffee7f0e");     // 0 form, 3 phys spk, 5 sysfx off, 6 full-range, 8 jack
    static readonly Guid PKEY_AudioEngine_DeviceFormat = new("f19f064d-082c-4e27-bc73-6882a1bb8e4c");
    static readonly Guid PKEY_EndpointMisc = new("b3f8fa53-0004-438e-9003-51a46e139bfc");      // 2 KS path, 3 allow excl, 4 excl priority
    // Undocumented: pid 2 holds the spatial sound format picked in Settings, as a blob ending in its
    // SpatialAudioFormatSubtype GUID (all zeros when off). Found by comparing the store before and after
    // switching Windows Sonic to Dolby Atmos; see docs/hardware-testing.md.
    static readonly Guid PKEY_SpatialFormat = new("8a845654-d6c3-4cd7-b4eb-243d4bd99032");

    const int AUDCLNT_E_UNSUPPORTED_FORMAT = unchecked((int)0x88890008);

    IMMDeviceEnumerator* _enumerator;
    readonly List<(string Key, nint Meter, int Channels)> _meters = new();
    readonly Dictionary<string, Dictionary<string, object?>> _hwProbeCache = new();

    public AudioCollector()
    {
        if (IntPtr.Size != 8) throw new PlatformNotSupportedException("AVPathInspector must run as a 64-bit process.");
        Guid clsid = CLSID_MMDeviceEnumerator, iid = IID_IMMDeviceEnumerator;
        void* p = null;
        PInvoke.CoCreateInstance(&clsid, null, CLSCTX.CLSCTX_ALL, &iid, &p).ThrowOnFailure();
        _enumerator = (IMMDeviceEnumerator*)p;
    }

    /// <summary>Forget cached exclusive-mode hardware probes (they're slow-ish and rarely change).</summary>
    public void ClearProbeCache() => _hwProbeCache.Clear();

    // ------------------------------------------------------------------ COM helpers

    static void Release(void* p)
    {
        if (p != null) ((IUnknown*)p)->Release();
    }

    static void* QueryInterface(void* unknown, Guid iid)
    {
        void* p = null;
        return ((IUnknown*)unknown)->QueryInterface(&iid, &p).Succeeded ? p : null;
    }

    static void* Activate(IMMDevice* dev, Guid iid)
    {
        void* p = null;
        return dev->Activate(&iid, CLSCTX.CLSCTX_ALL, null, &p).Succeeded ? p : null;
    }

    static string? TakeString(PWSTR s)
    {
        if (s.Value == null) return null;
        try { return s.ToString(); }
        finally { PInvoke.CoTaskMemFree(s.Value); }
    }

    static string? GetId(IMMDevice* dev)
    {
        PWSTR s = default;
        return dev->GetId(&s).Succeeded ? TakeString(s) : null;
    }

    string? DefaultId(EDataFlow flow, ERole role)
    {
        IMMDevice* d = null;
        if (_enumerator->GetDefaultAudioEndpoint(flow, role, &d).Failed || d == null) return null;
        try { return GetId(d); } finally { Release(d); }
    }

    static object? ReadProp(IPropertyStore* ps, Guid fmt, uint pid)
    {
        if (ps == null) return null;
        var key = new PropKey(fmt, pid);
        PropVar v = default;
        if (ps->GetValue((PROPERTYKEY*)&key, (PROPVARIANT*)&v).Failed) return null;
        try
        {
            switch (v.Vt)
            {
                case 31: return Marshal.PtrToStringUni(v.Ptr);                 // VT_LPWSTR
                case 30: return Marshal.PtrToStringAnsi(v.Ptr);                // VT_LPSTR
                case 19: return (long)v.U32;                                   // VT_UI4
                case 3: return (long)(int)v.U32;                               // VT_I4
                case 18: return (long)(v.U32 & 0xFFFF);                        // VT_UI2
                case 11: return (v.U32 & 0xFFFF) != 0;                         // VT_BOOL
                case 72: return Marshal.PtrToStructure<Guid>(v.Ptr).ToString(); // VT_CLSID
                case 65:                                                       // VT_BLOB
                    int size = (int)v.U32;
                    if (size <= 0 || size > 4096 || v.BlobPtr == 0) return null;
                    var b = new byte[size];
                    Marshal.Copy(v.BlobPtr, b, 0, size);
                    return b;
                default: return null;
            }
        }
        catch { return null; }
        finally { PInvoke.PropVariantClear((PROPVARIANT*)&v); }
    }

    /// <summary>The spatial format GUID as a lowercase string, "" when spatial sound is off, null if unknown.</summary>
    static string? SpatialFormat(object? v)
    {
        if (v is string s) return Guid.TryParse(s, out var g) ? (g == Guid.Empty ? "" : g.ToString()) : null;
        if (v is not byte[] b || b.Length < 16) return null;
        var guid = new Guid(b.AsSpan(b.Length - 16, 16));
        return guid == Guid.Empty ? "" : guid.ToString();
    }

    static bool? AsBool(object? o) => o switch
    {
        null => null,
        bool b => b,
        long l => l != 0,
        _ => null
    };

    // ------------------------------------------------------------------ WAVEFORMAT helpers

    static Dictionary<string, object?>? ParseWaveFormat(ReadOnlySpan<byte> b)
    {
        if (b.Length < 16) return null;
        int tag = BitConverter.ToUInt16(b[0..2]);
        var d = new Dictionary<string, object?>
        {
            ["tag"] = tag,
            ["channels"] = (int)BitConverter.ToUInt16(b[2..4]),
            ["rate"] = (long)BitConverter.ToUInt32(b[4..8]),
            ["bits"] = (int)BitConverter.ToUInt16(b[14..16]),
            ["validBits"] = (int)BitConverter.ToUInt16(b[14..16]),
        };
        if (tag == 0xFFFE && b.Length >= 40)
        {
            d["validBits"] = (int)BitConverter.ToUInt16(b[18..20]);
            d["channelMask"] = (long)BitConverter.ToUInt32(b[20..24]);
            d["subFormat"] = new Guid(b[24..40]).ToString();
        }
        return d;
    }

    static Dictionary<string, object?>? ParseWaveFormat(WAVEFORMATEX* p)
    {
        if (p == null) return null;
        byte* raw = (byte*)p;
        int cb = raw[16] | (raw[17] << 8);
        int len = Math.Clamp(18 + cb, 18, 256);
        return ParseWaveFormat(new ReadOnlySpan<byte>(raw, len));
    }

    static byte[] BuildFormat(int channels, uint mask, int rate, int bits, int validBits, bool isFloat)
    {
        var b = new byte[40];
        int block = channels * bits / 8;
        BitConverter.TryWriteBytes(b.AsSpan(0), (ushort)0xFFFE);
        BitConverter.TryWriteBytes(b.AsSpan(2), (ushort)channels);
        BitConverter.TryWriteBytes(b.AsSpan(4), (uint)rate);
        BitConverter.TryWriteBytes(b.AsSpan(8), (uint)(rate * block));
        BitConverter.TryWriteBytes(b.AsSpan(12), (ushort)block);
        BitConverter.TryWriteBytes(b.AsSpan(14), (ushort)bits);
        BitConverter.TryWriteBytes(b.AsSpan(16), (ushort)22);
        BitConverter.TryWriteBytes(b.AsSpan(18), (ushort)validBits);
        BitConverter.TryWriteBytes(b.AsSpan(20), mask);
        new Guid(isFloat ? "00000003-0000-0010-8000-00aa00389b71" : "00000001-0000-0010-8000-00aa00389b71")
            .TryWriteBytes(b.AsSpan(24));
        return b;
    }

    /// <summary>Exclusive-mode query: does the hardware accept this PCM layout? null = can't tell.</summary>
    static object? ProbeExclusive(IAudioClient* ac, int channels, uint[] masks)
    {
        int[] rates = { 48000, 44100 };
        (int bits, int valid)[] depths = { (16, 16), (32, 24), (24, 24), (32, 32) };
        bool unknown = false;
        foreach (var mask in masks)
            foreach (var rate in rates)
                foreach (var (bits, valid) in depths)
                {
                    var buf = BuildFormat(channels, mask, rate, bits, valid, false);
                    fixed (byte* pb = buf)
                    {
                        HRESULT hr = ac->IsFormatSupported(AUDCLNT_SHAREMODE.AUDCLNT_SHAREMODE_EXCLUSIVE, (WAVEFORMATEX*)pb, null);
                        if (hr.Value == 0) return true;
                        if (hr.Value != AUDCLNT_E_UNSUPPORTED_FORMAT) unknown = true; // e.g. exclusive not allowed / device busy
                    }
                }
        return unknown ? null : false;
    }

    /// <summary>Shared-mode query: would the engine take a float stream with this layout from an app?</summary>
    static object? ProbeShared(IAudioClient* ac, int channels, uint mask, int rate)
    {
        var buf = BuildFormat(channels, mask, rate, 32, 32, true);
        fixed (byte* pb = buf)
        {
            WAVEFORMATEX* closest = null;
            HRESULT hr = ac->IsFormatSupported(AUDCLNT_SHAREMODE.AUDCLNT_SHAREMODE_SHARED, (WAVEFORMATEX*)pb, &closest);
            try
            {
                if (hr.Value == 0) return "yes";
                if (hr.Value == 1 && closest != null)
                {
                    var f = ParseWaveFormat(closest);
                    return "closest:" + (f?["channels"] ?? "?");
                }
                if (hr.Value == AUDCLNT_E_UNSUPPORTED_FORMAT) return "no";
                return null;
            }
            finally { if (closest != null) PInvoke.CoTaskMemFree(closest); }
        }
    }

    // ------------------------------------------------------------------ snapshot

    void ReleaseMeters()
    {
        foreach (var m in _meters) Release((void*)m.Meter);
        _meters.Clear();
    }

    void AddMeter(string key, IAudioMeterInformation* meter)
    {
        uint ch = 0;
        if (meter->GetMeteringChannelCount(&ch).Failed || ch == 0) { Release(meter); return; }
        _meters.Add((key, (nint)meter, (int)Math.Min(ch, 32u)));
    }

    /// <summary>
    /// Enumerates every playback and recording endpoint. Re-arms the live meters for the
    /// endpoints and sessions found, so call this periodically to follow device changes.
    /// </summary>
    public List<Dictionary<string, object?>> Snapshot(List<string>? warnings = null)
    {
        ReleaseMeters();
        var list = new List<Dictionary<string, object?>>();
        string?[] defaults =
        {
            DefaultId(EDataFlow.eRender, ERole.eConsole), DefaultId(EDataFlow.eRender, ERole.eCommunications),
            DefaultId(EDataFlow.eCapture, ERole.eConsole), DefaultId(EDataFlow.eCapture, ERole.eCommunications),
        };

        foreach (var flow in new[] { EDataFlow.eRender, EDataFlow.eCapture })
        {
            IMMDeviceCollection* col = null;
            if (_enumerator->EnumAudioEndpoints(flow, (DEVICE_STATE)0xF, &col).Failed || col == null) continue;
            try
            {
                uint n = 0;
                col->GetCount(&n);
                for (uint i = 0; i < n; i++)
                {
                    IMMDevice* dev = null;
                    if (col->Item(i, &dev).Failed || dev == null) continue;
                    try
                    {
                        int f = flow == EDataFlow.eRender ? 0 : 1;
                        list.Add(ReadEndpoint(dev, flow == EDataFlow.eRender, defaults[f * 2], defaults[f * 2 + 1]));
                    }
                    catch (Exception ex) { warnings?.Add("Endpoint read failed: " + ex.Message); }
                    finally { Release(dev); }
                }
            }
            finally { Release(col); }
        }
        return list;
    }

    Dictionary<string, object?> ReadEndpoint(IMMDevice* dev, bool render, string? defaultId, string? defaultCommId)
    {
        var d = new Dictionary<string, object?>();
        string? id = GetId(dev);
        DEVICE_STATE stateRaw = default;
        dev->GetState(&stateRaw);
        int state = (int)stateRaw;
        d["id"] = id;
        d["flow"] = render ? "render" : "capture";
        d["state"] = state switch { 1 => "Active", 2 => "Disabled", 4 => "NotPresent", 8 => "Unplugged", _ => $"Unknown({state})" };
        d["isDefault"] = id != null && id == defaultId;
        d["isDefaultComm"] = id != null && id == defaultCommId;

        IPropertyStore* ps = null;
        dev->OpenPropertyStore(STGM.STGM_READ, &ps);
        try
        {
            d["name"] = ReadProp(ps, PKEY_Device, 14);
            d["deviceDesc"] = ReadProp(ps, PKEY_Device, 2);
            d["adapter"] = ReadProp(ps, PKEY_DeviceInterface, 2);
            d["formFactor"] = ReadProp(ps, PKEY_AudioEndpoint, 0);
            d["physicalSpeakers"] = ReadProp(ps, PKEY_AudioEndpoint, 3);
            d["fullRangeSpeakers"] = ReadProp(ps, PKEY_AudioEndpoint, 6);
            d["jackSubType"] = ReadProp(ps, PKEY_AudioEndpoint, 8);
            d["sysFxDisabled"] = AsBool(ReadProp(ps, PKEY_AudioEndpoint, 5)) ?? false;
            d["ksPath"] = ReadProp(ps, PKEY_EndpointMisc, 2);
            d["exclusiveAllowed"] = AsBool(ReadProp(ps, PKEY_EndpointMisc, 3));
            d["exclusivePriority"] = AsBool(ReadProp(ps, PKEY_EndpointMisc, 4));
            if (ReadProp(ps, PKEY_AudioEngine_DeviceFormat, 0) is byte[] fmt) d["deviceFormat"] = ParseWaveFormat(fmt);
            if (render) d["spatialFormat"] = SpatialFormat(ReadProp(ps, PKEY_SpatialFormat, 2));
        }
        finally { Release(ps); }

        if (state != 1) return d;

        // volume
        var vol = (IAudioEndpointVolume*)Activate(dev, IID_IAudioEndpointVolume);
        if (vol != null)
        {
            try
            {
                float s = 0, db = 0; BOOL mute = default; uint ch = 0;
                if (vol->GetMasterVolumeLevelScalar(&s).Succeeded) d["volume"] = Math.Round(s, 3);
                if (vol->GetMasterVolumeLevel(&db).Succeeded) d["volumeDb"] = Math.Round(db, 2);
                if (vol->GetMute(&mute).Succeeded) d["muted"] = (bool)mute;
                if (vol->GetChannelCount(&ch).Succeeded) d["channelCount"] = (int)ch;
            }
            finally { Release(vol); }
        }

        // live meter for the endpoint (kept until the next snapshot)
        var meter = (IAudioMeterInformation*)Activate(dev, IID_IAudioMeterInformation);
        if (meter != null && id != null) AddMeter("ep:" + id, meter);
        else Release(meter);

        // formats, period, probes
        var ac = (IAudioClient*)Activate(dev, IID_IAudioClient);
        if (ac != null)
        {
            try
            {
                int mixRate = 48000;
                WAVEFORMATEX* mix = null;
                if (ac->GetMixFormat(&mix).Succeeded && mix != null)
                {
                    var mf = ParseWaveFormat(mix);
                    PInvoke.CoTaskMemFree(mix);
                    d["mixFormat"] = mf;
                    if (mf?["rate"] is long r) mixRate = (int)r;
                }
                long defP = 0, minP = 0;
                if (ac->GetDevicePeriod(&defP, &minP).Succeeded)
                {
                    d["periodDefaultMs"] = Math.Round(defP / 10000.0, 2);
                    d["periodMinMs"] = Math.Round(minP / 10000.0, 2);
                }
                d["sharedProbe"] = new Dictionary<string, object?>
                {
                    ["2.0"] = ProbeShared(ac, 2, 0x3, mixRate),
                    ["5.1"] = ProbeShared(ac, 6, 0x60F, mixRate),
                    ["7.1"] = ProbeShared(ac, 8, 0x63F, mixRate),
                };
                if (id != null && !_hwProbeCache.TryGetValue(id, out var hw))
                {
                    hw = new Dictionary<string, object?>
                    {
                        ["2.0"] = ProbeExclusive(ac, 2, new uint[] { 0x3 }),
                        ["5.1"] = ProbeExclusive(ac, 6, new uint[] { 0x60F, 0x3F }),
                        ["7.1"] = ProbeExclusive(ac, 8, new uint[] { 0x63F }),
                    };
                    _hwProbeCache[id] = hw;
                }
                if (id != null) d["hwProbe"] = _hwProbeCache[id];
            }
            finally { Release(ac); }
        }

        d["sessions"] = ReadSessions(dev);
        if (render && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063)) d["spatial"] = ReadSpatial(dev);
        return d;
    }

    // ISpatialAudioClient exists from Windows 10 1703; the app itself requires 1903+.
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.15063")]
    static Dictionary<string, object?>? ReadSpatial(IMMDevice* dev)
    {
        var sc = (ISpatialAudioClient*)Activate(dev, IID_ISpatialAudioClient);
        if (sc == null) return null;
        try
        {
            var d = new Dictionary<string, object?>();
            Guid rs = IID_ISpatialAudioObjectRenderStream;
            HRESULT hr = sc->IsSpatialAudioStreamAvailable(&rs, null);
            d["available"] = hr.Value == 0;
            d["availableHr"] = "0x" + hr.Value.ToString("X8");
            uint n = 0;
            if (sc->GetMaxDynamicObjectCount(&n).Succeeded) d["dynamicObjects"] = (long)n;
            AudioObjectType mask = default;
            if (sc->GetNativeStaticObjectTypeMask(&mask).Succeeded) d["staticMask"] = (long)(uint)mask;
            return d;
        }
        finally { Release(sc); }
    }

    List<Dictionary<string, object?>> ReadSessions(IMMDevice* dev)
    {
        var list = new List<Dictionary<string, object?>>();
        var mgr = (IAudioSessionManager2*)Activate(dev, IID_IAudioSessionManager2);
        if (mgr == null) return list;
        IAudioSessionEnumerator* se = null;
        try
        {
            if (mgr->GetSessionEnumerator(&se).Failed || se == null) return list;
            int count = 0;
            se->GetCount(&count);
            for (int k = 0; k < count; k++)
            {
                IAudioSessionControl* ctl = null;
                if (se->GetSession(k, &ctl).Failed || ctl == null) continue;
                var c2 = (IAudioSessionControl2*)QueryInterface(ctl, IID_IAudioSessionControl2);
                try
                {
                    if (c2 == null) continue;
                    var s = new Dictionary<string, object?>();
                    AudioSessionState st = default;
                    c2->GetState(&st);
                    s["state"] = ((int)st) switch { 1 => "Active", 2 => "Expired", _ => "Inactive" };
                    uint pid = 0;
                    c2->GetProcessId(&pid);
                    s["pid"] = (long)pid;
                    PWSTR dn = default, inst = default;
                    s["displayName"] = c2->GetDisplayName(&dn).Succeeded ? TakeString(dn) : null;
                    string? key = c2->GetSessionInstanceIdentifier(&inst).Succeeded ? TakeString(inst) : null;
                    s["key"] = key ?? $"{pid}:{k}";
                    bool sys = c2->IsSystemSoundsSession().Value == 0;
                    s["system"] = sys;
                    s["process"] = sys ? "System Sounds" : pid == 0 ? null : ProcessName(pid);

                    var sv = (ISimpleAudioVolume*)QueryInterface(c2, IID_ISimpleAudioVolume);
                    if (sv != null)
                    {
                        try
                        {
                            float lv = 0; BOOL m = default;
                            if (sv->GetMasterVolume(&lv).Succeeded) s["volume"] = Math.Round(lv, 3);
                            if (sv->GetMute(&m).Succeeded) s["muted"] = (bool)m;
                        }
                        finally { Release(sv); }
                    }

                    var sm = (IAudioMeterInformation*)QueryInterface(c2, IID_IAudioMeterInformation);
                    if (sm != null)
                    {
                        uint mc = 0;
                        sm->GetMeteringChannelCount(&mc);
                        s["meterChannels"] = (int)mc;
                        AddMeter("s:" + s["key"], sm);   // takes ownership
                    }
                    list.Add(s);
                }
                finally { Release(c2); Release(ctl); }
            }
        }
        finally { Release(se); Release(mgr); }
        return list;
    }

    static readonly Dictionary<uint, string> _procNames = new();
    static string ProcessName(uint pid)
    {
        if (_procNames.TryGetValue(pid, out var n)) return n;
        try { n = Process.GetProcessById((int)pid).ProcessName; } catch { n = "PID " + pid; }
        if (_procNames.Count > 512) _procNames.Clear();
        return _procNames[pid] = n;
    }

    // ------------------------------------------------------------------ live meters

    /// <summary>Current per-channel peak (0..1) for every armed endpoint and session meter.</summary>
    public Dictionary<string, double[]> ReadMeters()
    {
        var result = new Dictionary<string, double[]>(_meters.Count);
        float* buf = stackalloc float[32];
        foreach (var (key, ptr, ch) in _meters)
        {
            var meter = (IAudioMeterInformation*)ptr;
            if (meter->GetChannelsPeakValues((uint)ch, buf).Failed) continue;   // e.g. device unplugged
            var arr = new double[ch];
            for (int c = 0; c < ch; c++) arr[c] = Math.Round(buf[c], 4);
            result[key] = arr;
        }
        return result;
    }

    public void Dispose()
    {
        ReleaseMeters();
        Release(_enumerator);
        _enumerator = null;
    }
}
