using Noctera.Core.Recap;

namespace Noctera.App.ViewModels;

/// <summary>One figure in "What Afina did for you".</summary>
public sealed record TotalTile(string Label, string Value, string Note);

/// <summary>
/// "What Afina did for you": the all-time totals on both homes. Only figures that were measured or recorded are shown,
/// so a new PC shows a short list that grows, never a row of zeros.
/// </summary>
public sealed class AfinaTotalsViewModel(AppServices services, SettingsViewModel settings) : ObservableObject
{
    private bool _loading;
    private string _since = "";

    private IReadOnlyList<TotalTile> _tiles = [];
    public IReadOnlyList<TotalTile> Tiles { get => _tiles; private set { Set(ref _tiles, value); Raise(nameof(HasTiles)); } }
    public bool HasTiles => Tiles.Count > 0;
    public string Since { get => _since; private set => Set(ref _since, value); }

    public async Task RefreshAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            var t = await Platform.Recaps.BuildTotalsAsync(services, settings.Current.FirstGrade, settings.Current.LastGrade);
            Show(t);
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException) { }
        finally { _loading = false; }
    }

    private void Show(AfinaTotals t)
    {
        var tiles = new List<TotalTile>();
        if (t.LastGrade is { } last)
            tiles.Add(t.GradeImproved
                ? new("PC GRADE", $"{t.FirstGrade} → {last}", "First checkup to latest")
                : new("PC GRADE", last, "Latest checkup"));
        if (t.BytesFreed > 0) tiles.Add(new("SPACE FREED", Format.Bytes(t.BytesFreed), "Junk cleared"));
        if (t.StartupSecondsSaved is { } saved && t.Startup is { } s)
            tiles.Add(new("FASTER START-UP", $"{saved:0.#} s", $"{s.From:0.#} s → {s.To:0.#} s"));
        if (t.FpsGained is { } fps && t.FpsGain is { } g)
            tiles.Add(new("FPS GAINED", $"+{fps:0}", $"{g.Game}: {g.From:0} → {g.To:0}"));
        if (t.Copies > 0) tiles.Add(new("AUTO-SAVE COPIES", t.Copies.ToString("N0"), "Safe copies of your work"));
        if (t.Changes > 0) tiles.Add(new("CHANGES IN PLACE", t.Changes.ToString("N0"), "Each one can be undone"));

        Tiles = tiles;
        Since = t.Since is { } since ? $"Since {since.LocalDateTime:d MMMM yyyy}" : "";
    }
}
