namespace Noctera.Core.Hardware;

/// <summary>Tells vendor and discrete-vs-integrated apart from the adapter name Windows reports.</summary>
public static class GpuClassifier
{
    public static GpuVendor Vendor(string name)
    {
        var n = name.ToUpperInvariant();
        if (n.Contains("NVIDIA") || n.Contains("GEFORCE") || n.Contains("QUADRO")) return GpuVendor.Nvidia;
        if (n.Contains("AMD") || n.Contains("RADEON")) return GpuVendor.Amd;
        if (n.Contains("INTEL")) return GpuVendor.Intel;
        return GpuVendor.Unknown;
    }

    public static bool IsDiscrete(string name)
    {
        var n = name.ToUpperInvariant();
        if (n.Contains("MICROSOFT BASIC") || n.Contains("REMOTE") || n.Contains("VIRTUAL")) return false;
        return Vendor(name) switch
        {
            GpuVendor.Nvidia => true,
            // "AMD Radeon(TM) Graphics" / "Radeon 780M" are integrated; RX / PRO / Vega 56-64 cards are discrete.
            GpuVendor.Amd => n.Contains(" RX ") || n.Contains("RX ") || n.Contains("RADEON PRO") || n.Contains("VEGA 56") || n.Contains("VEGA 64"),
            // Arc A-series and B-series cards are discrete; "Arc Graphics" in Core Ultra chips is integrated.
            GpuVendor.Intel => System.Text.RegularExpressions.Regex.IsMatch(n, @"ARC\(TM\) [AB]\d|ARC [AB]\d"),
            _ => false,
        };
    }
}
