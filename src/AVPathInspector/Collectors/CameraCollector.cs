using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.MediaFoundation;

namespace AVPathInspector.Collectors;

/// <summary>
/// Which processes have each camera open, from Media Foundation's sensor activity monitor (Windows 10 1809+).
/// Windows calls back whenever camera use changes; <see cref="Snapshot"/> returns the latest report. The
/// privacy usage log in the registry stopped being updated on Windows 11 build 26300, so this is the live source.
/// Never throws: on failure <see cref="Error"/> says why and the snapshot is empty.
/// </summary>
internal sealed unsafe class CameraCollector : IDisposable, IMFSensorActivitiesReportCallback.Interface
{
    const uint MF_VERSION = 0x00020070;     // MF_SDK_VERSION 2 << 16 | MF_API_VERSION 0x70 (mfapi.h)
    const uint MFSTARTUP_LITE = 1;          // no sockets: this only needs the sensor monitor

    readonly object _lock = new();
    List<object> _latest = new();
    IMFSensorActivityMonitor* _monitor;
    nint _ccw;                              // our callback as a COM object, kept alive until Dispose
    bool _mfStarted;

    public string? Error { get; private set; }

    public CameraCollector()
    {
        // The sensor activity monitor exists from Windows 10 1809.
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) { Error = "Camera use needs Windows 10 1809 or later to show."; return; }
        try
        {
            if (PInvoke.MFStartup(MF_VERSION, MFSTARTUP_LITE).Failed) { Error = "Media Foundation couldn't start, so camera use isn't shown."; return; }
            _mfStarted = true;
            _ccw = Wrappers.Instance.GetOrCreateComInterfaceForObject(this, CreateComInterfaceFlags.None);
            nint cb = 0;
            Guid iid = IMFSensorActivitiesReportCallback.IID_Guid;
            if (Marshal.QueryInterface(_ccw, in iid, out cb) != 0) { Error = "Camera activity callback couldn't be created."; return; }
            IMFSensorActivityMonitor* mon = null;
            HRESULT hr = PInvoke.MFCreateSensorActivityMonitor((IMFSensorActivitiesReportCallback*)cb, &mon);
            Marshal.Release(cb);
            if (hr.Failed || mon == null) { Error = $"Camera activity monitor unavailable (0x{hr.Value:X8})."; return; }
            _monitor = mon;
            if (_monitor->Start().Failed) Error = "Camera activity monitor didn't start.";
        }
        catch (Exception ex) { Error = "Camera activity unavailable: " + ex.Message; }
    }

    /// <summary>One entry per camera with an activity report: name, symbolicLink, processes[{pid, process, streaming, mode}].</summary>
    public List<object> Snapshot() { lock (_lock) return _latest; }

    // Called by Media Foundation on its own thread; only ever after the constructor's version check passed.
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.17763")]
    HRESULT IMFSensorActivitiesReportCallback.Interface.OnActivitiesReport(IMFSensorActivitiesReport* report)
    {
        try
        {
            var list = new List<object>();
            uint n = 0;
            if (report != null && report->GetCount(&n).Succeeded)
                for (uint i = 0; i < n; i++)
                {
                    IMFSensorActivityReport* r = null;
                    if (report->GetActivityReport(i, &r).Failed || r == null) continue;
                    try { list.Add(ReadSensor(r)); }
                    finally { r->Release(); }
                }
            lock (_lock) _latest = list;
        }
        catch { }
        return (HRESULT)0;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.17763")]
    static Dictionary<string, object?> ReadSensor(IMFSensorActivityReport* r)
    {
        var procs = new List<object>();
        uint pc = 0;
        if (r->GetProcessCount(&pc).Succeeded)
            for (uint j = 0; j < pc; j++)
            {
                IMFSensorProcessActivity* p = null;
                if (r->GetProcessActivity(j, &p).Failed || p == null) continue;
                try
                {
                    uint pid = 0; BOOL streaming = default; MFSensorDeviceMode mode = default;
                    p->GetProcessId(&pid);
                    p->GetStreamingState(&streaming);
                    p->GetStreamingMode(&mode);
                    procs.Add(new Dictionary<string, object?>
                    {
                        ["pid"] = (long)pid, ["process"] = ProcessName(pid), ["streaming"] = (bool)streaming,
                        ["mode"] = mode == MFSensorDeviceMode.MFSensorDeviceMode_Controller ? "controller" : "shared",
                    });
                }
                finally { p->Release(); }
            }
        return new Dictionary<string, object?>
        {
            ["name"] = ReadString((buf, cch, w) => r->GetFriendlyName(buf, cch, w)),
            ["symbolicLink"] = ReadString((buf, cch, w) => r->GetSymbolicLink(buf, cch, w)),
            ["processes"] = procs,
        };
    }

    delegate HRESULT StringGetter(PWSTR buf, uint cch, uint* written);
    static string? ReadString(StringGetter get)
    {
        char* buf = stackalloc char[1024];
        uint written = 0;
        if (get(new PWSTR(buf), 1024, &written).Failed) return null;
        return new string(buf).TrimEnd('\0');
    }

    static string? ProcessName(uint pid)
    {
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; } catch { return null; }
    }

    public void Dispose()
    {
        if (_monitor != null && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) { _monitor->Stop(); _monitor->Release(); _monitor = null; }
        if (_ccw != 0) { Marshal.Release(_ccw); _ccw = 0; }
        if (_mfStarted) { PInvoke.MFShutdown(); _mfStarted = false; }
    }

    /// <summary>Exposes <see cref="CameraCollector"/> to COM as IMFSensorActivitiesReportCallback.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.17763")]
    sealed class Wrappers : ComWrappers
    {
        public static readonly Wrappers Instance = new();
        static readonly ComInterfaceEntry* Entries = CreateEntries();

        static ComInterfaceEntry* CreateEntries()
        {
            var e = (ComInterfaceEntry*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(Wrappers), sizeof(ComInterfaceEntry));
            e->IID = IMFSensorActivitiesReportCallback.IID_Guid;
            e->Vtable = VTableOf<IMFSensorActivitiesReportCallback>();
            return e;
        }
        static nint VTableOf<T>() where T : unmanaged, IVTable => (nint)T.VTable;

        protected override ComInterfaceEntry* ComputeVtables(object obj, CreateComInterfaceFlags flags, out int count)
        {
            count = obj is CameraCollector ? 1 : 0;
            return count == 1 ? Entries : null;
        }
        protected override object CreateObject(nint externalComObject, CreateObjectFlags flags) => throw new NotSupportedException();
        protected override void ReleaseObjects(System.Collections.IEnumerable objects) => throw new NotSupportedException();
    }
}
