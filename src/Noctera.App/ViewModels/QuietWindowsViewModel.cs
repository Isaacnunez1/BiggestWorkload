using System.Collections.ObjectModel;
using System.Windows.Input;
using Noctera.App.Platform;
using Noctera.Core.Quiet;

namespace Noctera.App.ViewModels;

/// <summary>Quiet Windows: the ads, nags and background extras Windows adds, each with its own switch.</summary>
public sealed class QuietWindowsViewModel : ObservableObject
{
    private readonly AppServices _services;
    private string? _error;

    public QuietWindowsViewModel(AppServices services)
    {
        _services = services;
        foreach (var t in QuietCatalog.All) Items.Add(new QuietItem(t, this));
        QuietAllCommand = new AsyncCommand(async () =>
        {
            foreach (var i in Items.Where(i => !i.IsQuiet)) await i.SetAsync(true);
        }, () => Items.Any(i => !i.IsQuiet));
    }

    public ObservableCollection<QuietItem> Items { get; } = [];
    public ICommand QuietAllCommand { get; }
    public string? Error { get => _error; internal set { Set(ref _error, value); Raise(nameof(HasError)); } }
    public bool HasError => Error is not null;

    public string Summary
    {
        get
        {
            var quiet = Items.Count(i => i.IsQuiet);
            return quiet == Items.Count ? "Windows is quiet. Every switch below is off."
                : quiet == 0 ? "Everything below is still on, as Windows comes."
                : $"{quiet} of {Items.Count} turned off.";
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

public sealed class QuietItem : ObservableObject
{
    private readonly QuietTweak _tweak;
    private readonly QuietWindowsViewModel _page;
    private bool _busy;
    private string? _note;

    public QuietItem(QuietTweak tweak, QuietWindowsViewModel page)
    {
        _tweak = tweak;
        _page = page;
    }

    public string Title => _tweak.Title;
    public string Description => _tweak.Description;
    public string SwitchName => "Turn off " + _tweak.Title;
    public string? Note { get => _note; private set { Set(ref _note, value); Raise(nameof(HasNote)); } }
    public bool HasNote => Note is not null;

    /// <summary>On means quiet: the switch turns the Windows extra off.</summary>
    public bool IsQuiet
    {
        get => _page.Services.Quiet.IsQuiet(_tweak);
        set { if (value != IsQuiet) _ = SetAsync(value); }
    }

    public void Refresh() => Raise(nameof(IsQuiet));

    internal async Task SetAsync(bool quiet)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var s = _page.Services;
            if (quiet)
            {
                var point = s.Quiet.Apply(_tweak);
                await s.Store.SaveAsync(point);
            }
            else
            {
                var points = await s.Store.ListAsync();
                var last = points.Where(p => p.Action == QuietWindows.ActionName && p.UndoneAt is null
                                             && p.Previous.TryGetValue("id", out var id) && id == _tweak.Id)
                                 .OrderByDescending(p => p.CreatedAt).FirstOrDefault();
                if (last is not null) await s.Fixes.UndoAsync(last);
                else s.Quiet.Reset(_tweak);
            }
            if (!s.IsDemo) WindowsUserRegistry.Announce();
            Note = null;
            _page.Error = null;
        }
        catch (UnauthorizedAccessException)
        {
            Note = _tweak.IfRefused ?? "Windows didn't allow this change.";
        }
        catch (Exception e)
        {
            _page.Error = $"Could not change {Title}: {e.Message}";
        }
        finally { _busy = false; }
        Raise(nameof(IsQuiet));
        _page.Changed();
    }
}
