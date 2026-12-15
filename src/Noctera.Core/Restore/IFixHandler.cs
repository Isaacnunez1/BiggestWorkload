using Noctera.Core.Doctor;

namespace Noctera.Core.Restore;

/// <summary>Makes one kind of automatic change and can reverse it.</summary>
public interface IFixHandler
{
    /// <summary>Matches <see cref="Fix.Action"/> in rules.json.</summary>
    string Action { get; }

    /// <summary>Reads the current state, makes the change and returns what to save. Throws if nothing changed.</summary>
    Task<RestorePoint> ApplyAsync(Finding finding, CancellationToken ct = default);

    Task UndoAsync(RestorePoint point, CancellationToken ct = default);
}

/// <summary>Every change goes through here, so none happens without a restore point saved first.</summary>
public sealed class FixRunner(IEnumerable<IFixHandler> handlers, RestorePointStore store)
{
    private readonly Dictionary<string, IFixHandler> _handlers = handlers.ToDictionary(h => h.Action);

    public bool CanApply(Finding f) => f.Fix.Kind == FixKind.Automatic && _handlers.ContainsKey(f.Fix.Action);

    public async Task<RestorePoint> ApplyAsync(Finding finding, CancellationToken ct = default)
    {
        if (!_handlers.TryGetValue(finding.Fix.Action, out var handler))
            throw new InvalidOperationException($"No handler for '{finding.Fix.Action}'.");
        var point = await handler.ApplyAsync(finding, ct) with { RuleId = finding.RuleId, Subject = finding.Subject };
        await store.SaveAsync(point, ct);
        return point;
    }

    public async Task UndoAsync(RestorePoint point, CancellationToken ct = default)
    {
        if (point.UndoneAt is not null) return;
        if (!point.CanUndo) throw new InvalidOperationException($"'{point.Title}' cannot be undone.");
        if (!_handlers.TryGetValue(point.Action, out var handler))
            throw new InvalidOperationException($"No handler can undo '{point.Action}'.");
        await handler.UndoAsync(point, ct);
        await store.MarkUndoneAsync(point, ct);
    }
}
