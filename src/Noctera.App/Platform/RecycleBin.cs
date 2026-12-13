using System.Runtime.InteropServices;

namespace Noctera.App.Platform;

/// <summary>The Windows Recycle Bin, across all drives.</summary>
public interface IRecycleBin
{
    /// <summary>How much it holds, or null if Windows won't say.</summary>
    long? Bytes();
    /// <summary>Empties it without Windows' own confirmation (the person chose this in Clean up). True when it worked.</summary>
    bool Empty();
}

internal sealed class WindowsRecycleBin : IRecycleBin
{
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct QueryInfo
    {
        public int Size;
        public long Bytes;
        public long Items;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? rootPath, ref QueryInfo info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? rootPath, uint flags);

    private const uint NoConfirmation = 0x1, NoProgressUi = 0x2, NoSound = 0x4;

    public long? Bytes()
    {
        var info = new QueryInfo { Size = Marshal.SizeOf<QueryInfo>() };
        return SHQueryRecycleBin(null, ref info) == 0 ? info.Bytes : null;
    }

    public bool Empty()
    {
        var hr = SHEmptyRecycleBin(IntPtr.Zero, null, NoConfirmation | NoProgressUi | NoSound);
        // An already-empty bin answers E_UNEXPECTED on some Windows versions: that's still "empty".
        return hr == 0 || hr == unchecked((int)0x8000FFFF);
    }
}

/// <summary>Demo mode: a bin with something in it that empties in pretend.</summary>
internal sealed class DemoRecycleBin : IRecycleBin
{
    private long _bytes = 1_840_000_000;
    public long? Bytes() => _bytes;
    public bool Empty() { _bytes = 0; return true; }
}
