using System.Runtime.InteropServices;

namespace Noctera.App.Platform;

/// <summary>Reads and changes display modes through the Win32 display API.</summary>
internal static class DisplayModes
{
    public sealed record Display(
        string DeviceName, string AdapterName, bool IsPrimary,
        int Width, int Height, int BitsPerPixel, int CurrentHz, int MaxHz);

    /// <summary>Every display attached to the desktop, with the best refresh rate at its current resolution.</summary>
    public static IReadOnlyList<Display> List()
    {
        var result = new List<Display>();
        var device = NewDisplayDevice();
        for (uint i = 0; EnumDisplayDevices(null, i, ref device, 0); i++, device = NewDisplayDevice())
        {
            if ((device.StateFlags & DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) == 0) continue;
            var current = NewDevMode();
            if (!EnumDisplaySettings(device.DeviceName, ENUM_CURRENT_SETTINGS, ref current)) continue;

            var max = (int)current.dmDisplayFrequency;
            var mode = NewDevMode();
            for (var m = 0; EnumDisplaySettings(device.DeviceName, m, ref mode); m++, mode = NewDevMode())
            {
                if (mode.dmPelsWidth == current.dmPelsWidth && mode.dmPelsHeight == current.dmPelsHeight
                    && mode.dmBitsPerPel == current.dmBitsPerPel)
                    max = Math.Max(max, (int)mode.dmDisplayFrequency);
            }

            result.Add(new Display(
                device.DeviceName, device.DeviceString,
                (device.StateFlags & DISPLAY_DEVICE_PRIMARY_DEVICE) != 0,
                (int)current.dmPelsWidth, (int)current.dmPelsHeight, (int)current.dmBitsPerPel,
                (int)current.dmDisplayFrequency, max));
        }
        return result;
    }

    public static int CurrentHz(string deviceName)
    {
        var current = NewDevMode();
        return EnumDisplaySettings(deviceName, ENUM_CURRENT_SETTINGS, ref current)
            ? (int)current.dmDisplayFrequency
            : throw new InvalidOperationException($"Windows could not read the mode of {deviceName}.");
    }

    /// <summary>Changes only the refresh rate, keeping resolution and colour depth. Tested first, then saved.</summary>
    public static void SetRefreshRate(string deviceName, int hz)
    {
        var mode = NewDevMode();
        if (!EnumDisplaySettings(deviceName, ENUM_CURRENT_SETTINGS, ref mode))
            throw new InvalidOperationException($"Windows could not read the mode of {deviceName}.");

        mode.dmDisplayFrequency = (uint)hz;
        mode.dmFields = DM_DISPLAYFREQUENCY;

        var test = ChangeDisplaySettingsEx(deviceName, ref mode, IntPtr.Zero, CDS_TEST, IntPtr.Zero);
        if (test != DISP_CHANGE_SUCCESSFUL)
            throw new InvalidOperationException($"Windows will not run this display at {hz} Hz (code {test}).");

        var result = ChangeDisplaySettingsEx(deviceName, ref mode, IntPtr.Zero, CDS_UPDATEREGISTRY, IntPtr.Zero);
        if (result != DISP_CHANGE_SUCCESSFUL)
            throw new InvalidOperationException($"Windows could not switch to {hz} Hz (code {result}).");
    }

    private static DEVMODE NewDevMode() => new() { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };
    private static DISPLAY_DEVICE NewDisplayDevice() => new() { cb = (uint)Marshal.SizeOf<DISPLAY_DEVICE>() };

    private const int ENUM_CURRENT_SETTINGS = -1;
    private const uint DISPLAY_DEVICE_ATTACHED_TO_DESKTOP = 0x1;
    private const uint DISPLAY_DEVICE_PRIMARY_DEVICE = 0x4;
    private const uint DM_DISPLAYFREQUENCY = 0x400000;
    private const uint CDS_UPDATEREGISTRY = 0x1;
    private const uint CDS_TEST = 0x2;
    private const int DISP_CHANGE_SUCCESSFUL = 0;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public uint cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DEVMODE devMode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string lpszDeviceName, ref DEVMODE lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);
}
