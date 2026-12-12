using System.Collections.ObjectModel;
using System.Windows;
using Noctera.App.Platform;
using Noctera.Core.Render;

namespace Noctera.App.ViewModels;

/// <summary>Render watch: is a render running, is the PC kept awake, and the renders so far.</summary>
public sealed class RenderWatchViewModel : ObservableObject
{
    private readonly RenderWatchService _service;

    public RenderWatchViewModel(RenderWatchService service)
    {
        _service = service;
        service.Changed += _ => Application.Current?.Dispatcher.BeginInvoke(Refresh);
        Refresh();
    }

    public bool Enabled
    {
        get => _service.Settings.Enabled;
        set => _service.Update(_service.Settings with { Enabled = value });
    }

    public string SwitchText => Enabled ? "ON" : "OFF";
    public bool IsRendering => _service.Current is not null;

    public string Status
    {
        get
        {
            if (!Enabled) return "Off. The PC sleeps on its usual schedule, renders or not.";
            if (_service.Current is { } r)
                return $"{r.App} is rendering · {Format.Duration(r.Length(DateTimeOffset.Now))} so far";
            return _service.Last is { } s ? $"{s.App} is open. Waiting for a render." : "Waiting for a render.";
        }
    }

    public string Detail
    {
        get
        {
            if (!Enabled) return "";
            if (_service.Current is not null && _service.Last is { } s)
                return $"Processor {s.Cpu:P0} · graphics card {s.Gpu:P0}. The PC will not sleep until it finishes; the screen can still turn off. A note by the clock says when it is done.";
            return "When KeyShot, Blender, Rhino, Cinema 4D or another render app works flat out for 20 seconds, Noctera keeps the PC awake until it goes quiet, then tells you it finished.";
        }
    }

    public ObservableCollection<RenderHistoryItem> History { get; } = [];
    public bool HasHistory => History.Count > 0;

    public void Refresh()
    {
        History.Clear();
        foreach (var h in _service.History.Take(12))
            History.Add(new RenderHistoryItem(h.App, h.Started.LocalDateTime.ToString("ddd d MMM, HH:mm"),
                Format.Duration(h.Length(h.Started)), $"Mostly the {h.UsedMost}"));
        foreach (var n in new[] { nameof(Enabled), nameof(SwitchText), nameof(IsRendering), nameof(Status), nameof(Detail), nameof(HasHistory) })
            Raise(n);
    }
}

public sealed record RenderHistoryItem(string App, string When, string Length, string UsedMost);
