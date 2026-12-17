using System.Text.Json;
using Noctera.Core.Doctor;
using Noctera.Core.Restore;

namespace Noctera.Core.Quiet;

/// <summary>
/// The visual effects Windows draws for the current user. They are the same switches as
/// System › Advanced system settings › Performance › Visual effects, and change straight away.
/// </summary>
public enum Effect
{
    MinMaxAnimation,   // windows zoom when minimized and maximized
    ControlAnimation,  // controls and elements inside windows animate
    MenuAnimation,     // menus fade or slide into view
    MenuFade,          // menu items fade out after clicking
    ComboBoxAnimation, // drop-down lists slide open
    SmoothScrolling,   // lists scroll smoothly
    TooltipAnimation,  // tooltips fade or slide into view
    SelectionFade,     // a fading selection rectangle
    CursorShadow,      // the shadow under the mouse pointer
    DropShadow,        // shadows under windows and menus
    FullWindowDrag,    // window contents shown while dragging
}

/// <summary>Reads and sets the visual effects. All of them are on when Windows comes.</summary>
public interface IVisualEffects
{
    bool Get(Effect effect);
    void Set(Effect effect, bool on);
}

/// <summary>One switch on the Lighter Windows page: a group of looks traded for speed.</summary>
public sealed record LightTweak(string Id, string Title, string Description, IReadOnlyList<Effect> Effects, IReadOnlyList<RegValue> Values);

public static class LightCatalog
{
    private const string Advanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

    public static readonly IReadOnlyList<LightTweak> All =
    [
        new("animations", "Window animations",
            "Windows zooming as they open, minimize and maximize, and the taskbar's animations. Off, windows simply appear.",
            [Effect.MinMaxAnimation, Effect.ControlAnimation], [new(Advanced, "TaskbarAnimations", 0)]),
        new("transparency", "See-through glass",
            "The frosted, see-through taskbar, Start menu and window panels. Solid colors draw faster, most of all on PCs without a graphics card.",
            [], [new(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 0)]),
        new("fades", "Fades and slides",
            "Menus, lists and tooltips easing into view, and smooth scrolling in lists. Off, they open at once.",
            [Effect.MenuAnimation, Effect.MenuFade, Effect.ComboBoxAnimation, Effect.SmoothScrolling, Effect.TooltipAnimation, Effect.SelectionFade], []),
        new("shadows", "Shadows",
            "Shadows under windows, menus, the mouse pointer and the names of desktop icons.",
            [Effect.DropShadow, Effect.CursorShadow], [new(Advanced, "ListviewShadow", 0)]),
        new("peek", "Peek at the desktop",
            "The see-through preview of your desktop and windows when you point at the corner of the taskbar or at a window's thumbnail.",
            [], [new(@"Software\Microsoft\Windows\DWM", "EnableAeroPeek", 0)]),
        new("drag", "Window contents while dragging",
            "Windows redraw everything inside them as you move them. Off, you move an outline and the window follows when you let go.",
            [Effect.FullWindowDrag], []),
        new("thumbnails", "Picture previews in folders",
            "File Explorer shows icons instead of drawing a preview of every picture and document. Busy folders and shared drives open much faster.",
            [], [new(Advanced, "IconsOnly", 1)]),
    ];

    public static LightTweak? Find(string id) => All.FirstOrDefault(t => t.Id == id);
}

/// <summary>Turns each look off and back on, saving what it replaced so it can be put back exactly.</summary>
/// <remarks>Text smoothing (ClearType) is never touched: it costs next to nothing and keeps words easy to read.</remarks>
public sealed class LighterWindows(IUserRegistry registry, IVisualEffects effects)
{
    public const string ActionName = "lighter-windows";

    // Windows' own choice between "Let Windows choose", "Best appearance", "Best performance" and "Custom".
    // Once Afina sets effects one by one, this says Custom, so Windows doesn't put them back on its own.
    private const string FxKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects";
    private const string FxName = "VisualFXSetting";
    private const int Custom = 3;

    public bool IsLight(LightTweak t) =>
        t.Effects.All(e => !effects.Get(e)) && t.Values.All(v => registry.Read(v.Key, v.Name) == v.Quiet);

    /// <summary>Makes the change and returns the restore point to save.</summary>
    public RestorePoint Apply(LightTweak t)
    {
        var beforeValues = t.Values.Select(v => new QuietWindows.Saved(v.Key, v.Name, registry.Read(v.Key, v.Name))).ToList();
        var beforeEffects = t.Effects.ToDictionary(e => e, effects.Get);
        var fx = registry.Read(FxKey, FxName);
        var written = new List<QuietWindows.Saved>();
        var switched = new List<Effect>();
        try
        {
            if (t.Effects.Count > 0 && fx != Custom) registry.Write(FxKey, FxName, Custom);
            foreach (var v in t.Values)
            {
                registry.Write(v.Key, v.Name, v.Quiet);
                written.Add(beforeValues.First(b => b.Key == v.Key && b.Name == v.Name));
            }
            foreach (var e in t.Effects)
            {
                effects.Set(e, false);
                switched.Add(e);
            }
        }
        catch
        {
            // All or nothing.
            RestoreValues(written);
            foreach (var e in switched) effects.Set(e, beforeEffects[e]);
            if (t.Effects.Count > 0 && fx != Custom) RestoreValues([new(FxKey, FxName, fx)]);
            throw;
        }
        var previous = new Dictionary<string, string>
        {
            ["id"] = t.Id,
            ["values"] = JsonSerializer.Serialize(beforeValues),
            ["effects"] = JsonSerializer.Serialize(beforeEffects.ToDictionary(p => p.Key.ToString(), p => p.Value)),
        };
        if (t.Effects.Count > 0 && fx != Custom) previous["fx"] = fx?.ToString() ?? "";
        return new RestorePoint
        {
            Action = ActionName,
            Title = "Lighter Windows: " + t.Title,
            Change = "Turned off",
            Previous = previous,
        };
    }

    public void Undo(RestorePoint point)
    {
        RestoreValues(JsonSerializer.Deserialize<List<QuietWindows.Saved>>(point.Previous["values"]) ?? []);
        if (point.Previous.TryGetValue("effects", out var json))
        {
            foreach (var (name, on) in JsonSerializer.Deserialize<Dictionary<string, bool>>(json) ?? [])
                if (Enum.TryParse<Effect>(name, out var e)) effects.Set(e, on);
        }
        // Windows' own setting goes back only once no effect is still turned off by Afina.
        if (point.Previous.TryGetValue("fx", out var fx) && !LightCatalog.All.Any(t => t.Effects.Count > 0 && IsLight(t)))
            RestoreValues([new(FxKey, FxName, int.TryParse(fx, out var n) ? n : null)]);
    }

    /// <summary>Back to how Windows comes, for a switch with no restore point left.</summary>
    public void Reset(LightTweak t)
    {
        foreach (var v in t.Values) registry.Delete(v.Key, v.Name);
        foreach (var e in t.Effects) effects.Set(e, true);
    }

    private void RestoreValues(IEnumerable<QuietWindows.Saved> values)
    {
        foreach (var s in values)
        {
            if (s.Value is { } n) registry.Write(s.Key, s.Name, n);
            else registry.Delete(s.Key, s.Name);
        }
    }
}

/// <summary>Undo for Lighter Windows changes, from Tune-up › History › Undo changes.</summary>
public sealed class LighterWindowsFix(LighterWindows lighter) : IFixHandler
{
    public string Action => LighterWindows.ActionName;

    public Task<RestorePoint> ApplyAsync(Finding finding, CancellationToken ct = default) =>
        throw new NotSupportedException("Lighter Windows is changed from its own page.");

    public Task UndoAsync(RestorePoint point, CancellationToken ct = default)
    {
        lighter.Undo(point);
        return Task.CompletedTask;
    }
}

/// <summary>Visual effects in memory, for demo mode and tests: all on, as Windows comes.</summary>
public sealed class MemoryEffects : IVisualEffects
{
    private readonly Dictionary<Effect, bool> _on = Enum.GetValues<Effect>().ToDictionary(e => e, _ => true);
    public HashSet<Effect> Refused { get; } = [];

    public bool Get(Effect effect) => _on[effect];

    public void Set(Effect effect, bool on)
    {
        if (Refused.Contains(effect)) throw new InvalidOperationException(effect + " was refused.");
        _on[effect] = on;
    }
}
