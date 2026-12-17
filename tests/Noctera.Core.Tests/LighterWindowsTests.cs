using Noctera.Core.Quiet;
using Xunit;

namespace Noctera.Core.Tests;

public class LighterWindowsTests
{
    private const string FxKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects";

    [Fact]
    public void Apply_turns_the_look_off_and_undo_puts_it_back()
    {
        var reg = new MemoryRegistry();
        var fx = new MemoryEffects();
        var lighter = new LighterWindows(reg, fx);
        var t = LightCatalog.Find("animations")!;

        Assert.False(lighter.IsLight(t));
        var point = lighter.Apply(t);
        Assert.True(lighter.IsLight(t));
        Assert.False(fx.Get(Effect.MinMaxAnimation));
        Assert.Equal(0, reg.Read(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarAnimations"));
        Assert.Equal(3, reg.Read(FxKey, "VisualFXSetting")); // Windows now says Custom

        lighter.Undo(point);
        Assert.False(lighter.IsLight(t));
        Assert.True(fx.Get(Effect.MinMaxAnimation));
        Assert.Null(reg.Read(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarAnimations"));
        Assert.Null(reg.Read(FxKey, "VisualFXSetting")); // back to "Let Windows choose"
    }

    [Fact]
    public void Undo_restores_what_was_there_before_not_the_default()
    {
        var reg = new MemoryRegistry();
        var fx = new MemoryEffects();
        fx.Set(Effect.DropShadow, false); // the user had turned window shadows off themselves
        var lighter = new LighterWindows(reg, fx);
        var t = LightCatalog.Find("shadows")!;

        lighter.Undo(lighter.Apply(t));
        Assert.False(fx.Get(Effect.DropShadow));
        Assert.True(fx.Get(Effect.CursorShadow));
    }

    [Fact]
    public void Windows_own_setting_stays_custom_while_another_switch_is_still_on()
    {
        var reg = new MemoryRegistry();
        var lighter = new LighterWindows(reg, new MemoryEffects());
        var a = lighter.Apply(LightCatalog.Find("animations")!);
        lighter.Apply(LightCatalog.Find("fades")!);

        lighter.Undo(a);
        Assert.Equal(3, reg.Read(FxKey, "VisualFXSetting"));
    }

    [Fact]
    public void A_refused_effect_changes_nothing()
    {
        var reg = new MemoryRegistry();
        var fx = new MemoryEffects();
        fx.Refused.Add(Effect.CursorShadow);
        var lighter = new LighterWindows(reg, fx);

        Assert.ThrowsAny<Exception>(() => lighter.Apply(LightCatalog.Find("shadows")!));
        Assert.True(fx.Get(Effect.DropShadow));
        Assert.Null(reg.Read(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ListviewShadow"));
        Assert.Null(reg.Read(FxKey, "VisualFXSetting"));
    }

    [Fact]
    public void Registry_only_switches_work_and_reset_returns_to_how_windows_comes()
    {
        var reg = new MemoryRegistry();
        var fx = new MemoryEffects();
        var lighter = new LighterWindows(reg, fx);
        var glass = LightCatalog.Find("transparency")!;
        lighter.Apply(glass);
        Assert.True(lighter.IsLight(glass));
        Assert.Null(reg.Read(FxKey, "VisualFXSetting")); // no effects, so Windows' own choice is left alone

        var drag = LightCatalog.Find("drag")!;
        lighter.Apply(drag);
        lighter.Reset(drag);
        lighter.Reset(glass);
        Assert.False(lighter.IsLight(drag));
        Assert.False(lighter.IsLight(glass));
    }

    [Fact]
    public void Catalog_ids_are_unique_and_text_smoothing_is_never_touched()
    {
        Assert.Equal(LightCatalog.All.Count, LightCatalog.All.Select(t => t.Id).Distinct().Count());
        Assert.All(LightCatalog.All.SelectMany(t => t.Values), v => Assert.DoesNotContain("FontSmoothing", v.Name));
        Assert.All(LightCatalog.All, t => Assert.True(t.Effects.Count + t.Values.Count > 0));
    }
}
