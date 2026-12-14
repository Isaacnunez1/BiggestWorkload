namespace Noctera.Core.Snapshots;

/// <summary>
/// Without the Rhino plug-in, the only copy of work not yet saved is Rhino's own AutoSave file. Auto-save keeps it as the
/// next numbered copy of the model it belongs to, so "Pavilion_004.3dm" holds what was on screen, not the last save.
/// </summary>
public static class RhinoAutosaves
{
    /// <summary>
    /// Which open model an AutoSave file belongs to: the one whose name it carries ("Pavilion_autosave.3dm"), or the only
    /// model open when there is only one AutoSave to go by. Null when it can't be told, so no model gets another's work.
    /// </summary>
    /// <param name="models">The models open in Rhino now, as full paths.</param>
    /// <param name="fresh">How many AutoSave files Rhino wrote lately.</param>
    public static string? Owner(string autosave, IReadOnlyList<string> models, int fresh)
    {
        var name = Path.GetFileNameWithoutExtension(OpenFiles.FileName(autosave));
        var named = models
            .Select(m => (Model: m, Stem: Path.GetFileNameWithoutExtension(OpenFiles.FileName(m))))
            .Where(m => m.Stem.Length > 0 && name.Contains(m.Stem, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(m => m.Stem.Length)
            .Select(m => m.Model).FirstOrDefault();
        if (named is not null) return named;
        return models.Count == 1 && fresh == 1 ? models[0] : null;
    }
}
