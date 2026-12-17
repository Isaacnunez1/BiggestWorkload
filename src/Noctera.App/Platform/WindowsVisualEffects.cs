using System.ComponentModel;
using System.Runtime.InteropServices;
using Noctera.Core.Quiet;

namespace Noctera.App.Platform;

/// <summary>
/// Windows' visual effects for the current user, through SystemParametersInfo: the same switches as
/// Performance Options › Visual effects. Changes are saved to the user's profile and show straight away.
/// </summary>
internal sealed class WindowsVisualEffects : IVisualEffects
{
    private const uint SPIF_UPDATEINIFILE = 0x01, SPIF_SENDCHANGE = 0x02;
    private const uint SPI_GETANIMATION = 0x0048, SPI_SETANIMATION = 0x0049;
    private const uint SPI_GETDRAGFULLWINDOWS = 0x0026, SPI_SETDRAGFULLWINDOWS = 0x0025;

    // The effects that are a plain on/off: the "set" code is always the "get" code plus one.
    private static readonly Dictionary<Effect, uint> Simple = new()
    {
        [Effect.ControlAnimation] = 0x1042,  // SPI_GETCLIENTAREAANIMATION
        [Effect.MenuAnimation] = 0x1002,     // SPI_GETMENUANIMATION
        [Effect.MenuFade] = 0x1012,          // SPI_GETMENUFADE
        [Effect.ComboBoxAnimation] = 0x1004, // SPI_GETCOMBOBOXANIMATION
        [Effect.SmoothScrolling] = 0x1006,   // SPI_GETLISTBOXSMOOTHSCROLLING
        [Effect.TooltipAnimation] = 0x1016,  // SPI_GETTOOLTIPANIMATION
        [Effect.SelectionFade] = 0x1014,     // SPI_GETSELECTIONFADE
        [Effect.CursorShadow] = 0x101A,      // SPI_GETCURSORSHADOW
        [Effect.DropShadow] = 0x1024,        // SPI_GETDROPSHADOW
    };

    public bool Get(Effect effect)
    {
        if (effect == Effect.MinMaxAnimation)
        {
            var info = new AnimationInfo { cbSize = (uint)Marshal.SizeOf<AnimationInfo>() };
            Check(SystemParametersInfo(SPI_GETANIMATION, info.cbSize, ref info, 0));
            return info.iMinAnimate != 0;
        }
        var get = effect == Effect.FullWindowDrag ? SPI_GETDRAGFULLWINDOWS : Simple[effect];
        int on = 0;
        Check(SystemParametersInfo(get, 0, ref on, 0));
        return on != 0;
    }

    public void Set(Effect effect, bool on)
    {
        const uint save = SPIF_UPDATEINIFILE | SPIF_SENDCHANGE;
        if (effect == Effect.MinMaxAnimation)
        {
            var info = new AnimationInfo { cbSize = (uint)Marshal.SizeOf<AnimationInfo>(), iMinAnimate = on ? 1 : 0 };
            Check(SystemParametersInfo(SPI_SETANIMATION, info.cbSize, ref info, save));
        }
        else if (effect == Effect.FullWindowDrag)
            Check(SystemParametersInfo(SPI_SETDRAGFULLWINDOWS, on ? 1u : 0u, IntPtr.Zero, save));
        else
            Check(SystemParametersInfo(Simple[effect] + 1, 0, on ? 1 : 0, save));
    }

    /// <summary>
    /// CI: "--lighter-check --result file" turns every Lighter Windows look on, then off with its switch, on the real
    /// (throwaway) Windows, checks Windows reports it off, undoes it, and checks everything is back exactly as before.
    /// </summary>
    public static int RunCheck(string[] args)
    {
        var i = Array.FindIndex(args, a => a.Equals("--result", StringComparison.OrdinalIgnoreCase));
        var lines = new List<string>();
        var failed = false;
        var effects = new WindowsVisualEffects();
        var registry = new WindowsUserRegistry();
        var lighter = new LighterWindows(registry, effects);
        try
        {
            lines.Add("effects before: " + string.Join(", ", Enum.GetValues<Effect>().Select(e => $"{e}={effects.Get(e)}")));
            foreach (var t in LightCatalog.All)
            {
                // CI's Windows Server comes with most effects off, so each look is turned on first:
                // that way turning it off, and back on, is a real change in both directions.
                lighter.Reset(t);
                var onFirst = !lighter.IsLight(t) && t.Effects.All(effects.Get);
                var before = Enum.GetValues<Effect>().ToDictionary(e => e, effects.Get);
                var regBefore = t.Values.Select(v => registry.Read(v.Key, v.Name)).ToList();
                var point = lighter.Apply(t);
                var light = lighter.IsLight(t);
                lighter.Undo(point);
                var back = Enum.GetValues<Effect>().All(e => effects.Get(e) == before[e])
                           && t.Values.Select(v => registry.Read(v.Key, v.Name)).SequenceEqual(regBefore);
                lines.Add($"{t.Id}: on first={onFirst} off={light} restored={back}");
                failed |= !onFirst || !light || !back;
            }
        }
        catch (Exception e)
        {
            lines.Add("error: " + e.Message);
            failed = true;
        }
        if (i >= 0 && i + 1 < args.Length) System.IO.File.WriteAllLines(args[i + 1], lines);
        return failed ? 1 : 0;
    }

    private static void Check(bool ok)
    {
        if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AnimationInfo
    {
        public uint cbSize;
        public int iMinAnimate;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, ref int value, uint winIni);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, ref AnimationInfo value, uint winIni);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, IntPtr value, uint winIni);

    // The "set" calls for plain on/off effects pass the new value itself, not a pointer to it.
    private static bool SystemParametersInfo(uint action, uint param, int value, uint winIni) =>
        SystemParametersInfo(action, param, (IntPtr)value, winIni);
}
