using System.Collections.ObjectModel;
using System.Windows.Input;

namespace Noctera.App.ViewModels;

/// <summary>The two sides of Noctera: tools for games, and tools for creative work.</summary>
public enum Side { Gaming, Creative }

/// <summary>One of the few places in the sidebar, named for what people want rather than for a feature.</summary>
/// <param name="side">The side it belongs to; null for places on both (Home, Your PC).</param>
public sealed class NavSection(string key, string label, string subtitle, string icon, Side? side = null) : ObservableObject
{
    public Side? Side { get; } = side;
    private bool _attention;
    public string Key { get; } = key;
    public string Label { get; } = label;
    public string Subtitle { get; } = subtitle;
    /// <summary>Path data for the 24×24 line icon.</summary>
    public string Icon { get; } = icon;
    /// <summary>Shows a small gold dot: something here is waiting for the person.</summary>
    public bool NeedsAttention { get => _attention; set => Set(ref _attention, value); }
    private bool _shown = true;
    /// <summary>On the side the sidebar shows now (Home and Your PC always are).</summary>
    public bool IsShown { get => _shown; set => Set(ref _shown, value); }
}

/// <summary>A sidebar section with several pages, shown as tabs along the top.</summary>
public sealed class SectionPage : ObservableObject
{
    private SectionTab _current;

    public SectionPage(string key, IReadOnlyList<SectionTab> tabs)
    {
        Key = key;
        Tabs = new ObservableCollection<SectionTab>(tabs);
        _current = tabs[0];
        _current.IsSelected = true;
    }

    public string Key { get; }
    public ObservableCollection<SectionTab> Tabs { get; }
    public SectionTab CurrentTab => _current;
    public object CurrentPage => _current.Page;

    public void Select(SectionTab tab)
    {
        if (tab == _current) return;
        _current.IsSelected = false;
        _current = tab;
        tab.IsSelected = true;
        Raise(nameof(CurrentTab));
        Raise(nameof(CurrentPage));
    }
}

public sealed class SectionTab(string key, string label, object page, Action<string> navigate) : ObservableObject
{
    private bool _selected;
    public string Key { get; } = key;
    public string Label { get; } = label;
    public object Page { get; } = page;
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
    public ICommand SelectCommand { get; } = new RelayCommand(() => navigate(key));
}

/// <summary>A tab that holds a few related pages, picked by a row of small links under the tabs (e.g. Health: Drivers · Heat check).</summary>
public sealed class SubPages : ObservableObject
{
    private SubPage _current;

    public SubPages(IReadOnlyList<SubPage> items)
    {
        Items = items;
        _current = items[0];
        _current.IsSelected = true;
    }

    public IReadOnlyList<SubPage> Items { get; }
    public SubPage Current => _current;
    public object CurrentPage => _current.Page;
    public bool Has(string key) => Items.Any(i => i.Key == key);

    public void Select(string key)
    {
        var next = Items.FirstOrDefault(i => i.Key == key);
        if (next is null || next == _current) return;
        _current.IsSelected = false;
        _current = next;
        next.IsSelected = true;
        Raise(nameof(Current));
        Raise(nameof(CurrentPage));
    }
}

public sealed class SubPage(string key, string label, object page, Action<string> navigate) : ObservableObject
{
    private bool _selected;
    public string Key { get; } = key;
    public string Label { get; } = label;
    public object Page { get; } = page;
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
    public ICommand SelectCommand { get; } = new RelayCommand(() => navigate(key));
}
