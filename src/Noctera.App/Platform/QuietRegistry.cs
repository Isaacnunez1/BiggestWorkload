using System.Runtime.InteropServices;
using Microsoft.Win32;
using Noctera.Core.Quiet;

namespace Noctera.App.Platform;

/// <summary>HKEY_CURRENT_USER, for Quiet Windows.</summary>
internal sealed class WindowsUserRegistry : IUserRegistry
{
    public int? Read(string key, string name)
    {
        using var k = Registry.CurrentUser.OpenSubKey(key);
        return k?.GetValue(name) is int v ? v : null;
    }

    public void Write(string key, string name, int value)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(key, writable: true);
            k.SetValue(name, value, RegistryValueKind.DWord);
        }
        catch (System.Security.SecurityException e) { throw new UnauthorizedAccessException(e.Message, e); }
    }

    public void Delete(string key, string name)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(key, writable: true);
            k?.DeleteValue(name, throwOnMissingValue: false);
        }
        catch (System.Security.SecurityException e) { throw new UnauthorizedAccessException(e.Message, e); }
    }

    /// <summary>Tells Explorer and the taskbar the settings changed, so most show straight away.</summary>
    public static void Announce()
    {
        foreach (var area in new[] { "TraySettings", "Policy", "ImmersiveColorSet" })
            SendMessageTimeout((IntPtr)0xffff, 0x001A, IntPtr.Zero, area, 0x0002, 1000, out _);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);
}
