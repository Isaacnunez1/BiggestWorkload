using System.Collections.ObjectModel;
using System.Windows.Input;
using Noctera.App.Platform;
using Noctera.Core.Quiet;

namespace Noctera.App.ViewModels;

/// <summary>
/// Lighter Windows: trades Windows' eye candy (animations, see-through glass, shadows, fades) for speed,
/// one switch each. Made for everyday office PCs, and in both worlds' Tune-up.
/// </summary>
public sealed class LighterWindowsViewModel : ObservableObject
{
    private readonly AppServices _services;
    private string? _error;

    public LighterWindowsViewModel(AppServices services)
    {
        _services = services;
        foreach (var t in LightCatalog.All) Items.Add(new LightItem(t, this));
        LightenAllCommand = new AsyncCommand(async () =>
        {
            foreach (var i in Items.Where(i => !i.IsLight)) await i.SetAsync(true);
        }, () => Items.Any(i => !i.IsLight));
    }

    public ObservableCollection<LightItem> Items { get; } = [];
    public ICommand LightenAllCommand { get; }
    public string? Error { get => _error; internal set { Set(ref _error, value); Raise(nameof(HasError)); } }
    public bool HasError => Error is not null;

    public string Summary
    {
        get
        {
            var light = Items.Count(i => i.IsLight);
            return light == Items.Count ? "Windows is as light as it gets. Every look below is off."
                : light == 0 ? "Every look below is on, as Windows comes."
                : $"{light} of {Items.Count} looks turned off.";
        }
    }

    public void Open()
    {
        foreach (var i in Items) i.Refresh();
        Raise(nameof(Summary));
        CommandManager.InvalidateRequerySuggested();
    }

    internal AppServices Services => _services;
    internal void Changed() { Raise(nameof(Summary)); CommandManager.InvalidateRequerySuggested(); }
}

public sealed class LightItem : ObservableObject
{
    private readonly LightTweak _tweak;
    private readonly LighterWindowsViewModel _page;
    private bool _busy;

    public LightItem(LightTweak tweak, LighterWindowsViewModel page)
    {
        _tweak = tweak;
        _page = page;
    }

    public string Title => _tweak.Title;
    public string Description => _tweak.Description;
    public string SwitchName => "Turn off " + _tweak.Title;

    /// <summary>On means lighter: the switch turns the Windows look off.</summary>
    public bool IsLight
    {
        get
        {
            try { return _page.Services.Lighter.IsLight(_tweak); }
            catch { return false; }
        }
        set { if (value != IsLight) _ = SetAsync(value); }
    }

    public void Refresh() => Raise(nameof(IsLight));

    internal async Task SetAsync(bool light)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var s = _page.Services;
            if (light)
            {
                var point = s.Lighter.Apply(_tweak);
                await s.Store.SaveAsync(point);
            }
            else
            {
                var points = await s.Store.ListAsync();
                var last = points.Where(p => p.Action == LighterWindows.ActionName && p.UndoneAt is null
                                             && p.Previous.TryGetValue("id", out var id) && id == _tweak.Id)
                                 .OrderByDescending(p => p.CreatedAt).FirstOrDefault();
                if (last is not null) await s.Fixes.UndoAsync(last);
                else s.Lighter.Reset(_tweak);
            }
            if (!s.IsDemo) WindowsUserRegistry.Announce();
            _page.Error = null;
        }
        catch (Exception e)
        {
            _page.Error = $"Could not change {Title}: {e.Message}";
        }
        finally { _busy = false; }
        Raise(nameof(IsLight));
        _page.Changed();
    }
}
