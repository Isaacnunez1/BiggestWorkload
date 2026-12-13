using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Noctera.Core.Localization;

namespace Noctera.App.Platform;

/// <summary>
/// Puts <see cref="Translator"/> on screen: every TextBlock and Run is translated as it appears and whenever
/// its text changes, without touching its binding, and is put back in English when the language changes back.
/// </summary>
public static class ScreenTranslator
{
    private sealed class State
    {
        public string English = "";
        public string Shown = "";
        public string? Fixed; // a part of a two-part heading
        public bool Busy;
        public bool Hooked;
        public List<Run>? Runs;
    }

    private static readonly ConditionalWeakTable<DependencyObject, State> States = new();
    private static readonly HashSet<DependencyObject> OnScreen = [];
    private static readonly DependencyPropertyDescriptor TextBlockText = DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
    private static readonly DependencyPropertyDescriptor RunText = DependencyPropertyDescriptor.FromProperty(Run.TextProperty, typeof(Run));

    public static void Install()
    {
        Translator.UseDictionary(() =>
        {
            using var stream = typeof(ScreenTranslator).Assembly.GetManifestResourceStream("Noctera.App.Localization.es.json");
            return stream is null ? null : new System.IO.StreamReader(stream).ReadToEnd();
        });
        EventManager.RegisterClassHandler(typeof(TextBlock), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnLoaded));
        EventManager.RegisterClassHandler(typeof(TextBlock), FrameworkElement.UnloadedEvent, new RoutedEventHandler(OnUnloaded));
        Translator.Changed += Refresh;
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBlock tb) return;
        var state = States.GetOrCreateValue(tb);
        if (state.Hooked) return;
        state.Hooked = true;
        OnScreen.Add(tb);

        var hasText = tb.ReadLocalValue(TextBlock.TextProperty) != DependencyProperty.UnsetValue
                      || System.Windows.Data.BindingOperations.IsDataBound(tb, TextBlock.TextProperty);
        if (hasText || tb.Inlines.Count == 0)
        {
            TextBlockText.AddValueChanged(tb, OnTextBlockChanged);
            Apply(tb, TextBlock.TextProperty, state);
            return;
        }

        state.Runs = [];
        Collect(tb.Inlines, state.Runs);
        foreach (var run in state.Runs)
        {
            RunText.AddValueChanged(run, OnRunChanged);
            Apply(run, Run.TextProperty, States.GetOrCreateValue(run));
        }
        ApplyPair(state.Runs);
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBlock tb || !States.TryGetValue(tb, out var state) || !state.Hooked) return;
        state.Hooked = false;
        OnScreen.Remove(tb);
        TextBlockText.RemoveValueChanged(tb, OnTextBlockChanged);
        if (state.Runs is { } runs)
            foreach (var run in runs) RunText.RemoveValueChanged(run, OnRunChanged);
        state.Runs = null;
    }

    private static void Collect(InlineCollection inlines, List<Run> into)
    {
        foreach (var inline in inlines)
        {
            if (inline is Run run) into.Add(run);
            else if (inline is Span span) Collect(span.Inlines, into);
        }
    }

    private static void OnTextBlockChanged(object? sender, EventArgs e)
    {
        if (sender is TextBlock tb && States.TryGetValue(tb, out var s)) Apply(tb, TextBlock.TextProperty, s);
    }

    private static void OnRunChanged(object? sender, EventArgs e)
    {
        if (sender is Run run && States.TryGetValue(run, out var s)) Apply(run, Run.TextProperty, s);
    }

    private static void Apply(DependencyObject d, DependencyProperty p, State s)
    {
        if (s.Busy) return;
        var current = d.GetValue(p) as string ?? "";
        if (current != s.Shown) s.English = current; // new text from the app, in English
        var want = Translator.IsSpanish ? s.Fixed ?? Translator.T(s.English) : s.English;
        s.Shown = want;
        if (want == current) return;
        s.Busy = true;
        try { d.SetCurrentValue(p, want); }
        finally { s.Busy = false; }
    }

    private static void ApplyPair(List<Run> runs)
    {
        var words = runs.Where(r => !string.IsNullOrWhiteSpace(States.GetOrCreateValue(r).English)).ToList();
        var pair = Translator.Pair(words.Select(r => States.GetOrCreateValue(r).English.Trim()).ToList());
        for (var i = 0; i < words.Count; i++)
        {
            var s = States.GetOrCreateValue(words[i]);
            var next = pair?[i];
            if (s.Fixed == next) continue;
            s.Fixed = next;
            Apply(words[i], Run.TextProperty, s);
        }
    }

    private static void Refresh()
    {
        foreach (var d in OnScreen.ToList())
        {
            if (!States.TryGetValue(d, out var s)) continue;
            if (s.Runs is { } runs)
            {
                foreach (var run in runs)
                    if (States.TryGetValue(run, out var rs)) { rs.Fixed = null; Apply(run, Run.TextProperty, rs); }
                ApplyPair(runs);
            }
            else Apply(d, TextBlock.TextProperty, s);
        }
    }
}
