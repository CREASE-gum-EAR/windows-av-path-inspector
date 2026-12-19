using System.Runtime.InteropServices;

namespace AVPathInspector.Collectors;

/// <summary>
/// Active displays: current mode, highest refresh at that resolution, highest mode, attached monitor.
/// Uses classic user32 P/Invoke (flat functions + plain structs; no COM vtables involved).
/// </summary>
internal static class DisplayCollector
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DEVMODE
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

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplayDevicesW")]
    static extern bool EnumDisplayDevices(string? device, uint devNum, ref DISPLAY_DEVICE dd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplaySettingsW")]
    static extern bool EnumDisplaySettings(string device, int modeNum, ref DEVMODE dm);

    static DISPLAY_DEVICE NewDevice() => new() { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
    static DEVMODE NewMode() => new() { dmSize = (short)Marshal.SizeOf<DEVMODE>() };

    public static List<object> Collect(List<string> warnings)
    {
        var list = new List<object>();
        try
        {
            for (uint i = 0; i < 64; i++)
            {
                var dd = NewDevice();
                if (!EnumDisplayDevices(null, i, ref dd, 0)) break;
                if ((dd.StateFlags & 0x1) == 0) continue;   // not attached to the desktop
                var d = new Dictionary<string, object?>
                {
                    ["device"] = dd.DeviceName, ["adapter"] = dd.DeviceString, ["primary"] = (dd.StateFlags & 0x4) != 0,
                };
                var cur = NewMode();
                int w = 0, h = 0;
                if (EnumDisplaySettings(dd.DeviceName, -1, ref cur))
                {
                    w = cur.dmPelsWidth; h = cur.dmPelsHeight;
                    d["width"] = w; d["height"] = h; d["bpp"] = cur.dmBitsPerPel; d["hz"] = cur.dmDisplayFrequency;
                    d["x"] = cur.dmPositionX; d["y"] = cur.dmPositionY; d["orientation"] = cur.dmDisplayOrientation;
                }
                int maxHz = 0, maxW = 0, maxH = 0;
                for (int m = 0; m < 4000; m++)
                {
                    var mm = NewMode();
                    if (!EnumDisplaySettings(dd.DeviceName, m, ref mm)) break;
                    if (mm.dmPelsWidth == w && mm.dmPelsHeight == h && mm.dmDisplayFrequency > maxHz) maxHz = mm.dmDisplayFrequency;
                    if ((long)mm.dmPelsWidth * mm.dmPelsHeight > (long)maxW * maxH) { maxW = mm.dmPelsWidth; maxH = mm.dmPelsHeight; }
                }
                d["maxHzAtRes"] = maxHz; d["maxWidth"] = maxW; d["maxHeight"] = maxH;
                var mon = NewDevice();
                if (EnumDisplayDevices(dd.DeviceName, 0, ref mon, 0)) { d["monitor"] = mon.DeviceString; d["monitorId"] = mon.DeviceID; }
                list.Add(d);
            }
        }
        catch (Exception ex) { warnings.Add("Display enumeration failed: " + ex.Message); }
        return list;
    }
}
