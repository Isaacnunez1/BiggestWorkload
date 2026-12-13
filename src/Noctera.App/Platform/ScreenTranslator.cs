using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Noctera.Core.Localization;

namespace Noctera.App.Platform;

/// <summary>
/// Puts <see cref="Translator"/> on screen. While Spanish is chosen, every window is walked after each layout
/// pass and each TextBlock (or its Runs) is translated, and translated again whenever the app changes its text.
/// The binding that feeds the text is left in place; going back to English puts the original text back.
/// </summary>
public static class ScreenTranslator
{
    private sealed class State
    {
        public string English = "";
        public string Shown = "";
        public string? Fixed; // one part of a two-part heading
        public bool Busy;
        public bool Hooked;
        public List<Run>? Runs;
    }

    private static readonly ConditionalWeakTable<DependencyObject, State> States = new();
    private static readonly List<WeakReference<TextBlock>> Seen = [];
    private static bool _scanQueued;

    /// <summary>Follows a piece of text: a one-way binding to it, so its changes arrive here without holding it alive.</summary>
    private static readonly DependencyProperty WatchProperty = DependencyProperty.RegisterAttached(
        "Watch", typeof(string), typeof(ScreenTranslator), new PropertyMetadata(null, OnWatched));

    public static void Install()
    {
        Translator.UseDictionary(() =>
        {
            using var stream = typeof(ScreenTranslator).Assembly.GetManifestResourceStream("Noctera.App.Localization.es.json");
            return stream is null ? null : new System.IO.StreamReader(stream).ReadToEnd();
        });
        // Catches text as it appears, where WPF raises Loaded to class handlers; the scan below catches the rest.
        EventManager.RegisterClassHandler(typeof(TextBlock), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) =>
        {
            if (Translator.IsSpanish && s is TextBlock tb) Hook(tb);
        }));
        Translator.Changed += () => { Refresh(); QueueScan(); };
    }

    /// <summary>Translates this window's text from now on.</summary>
    public static void Watch(Window window)
    {
        window.LayoutUpdated += (_, _) => QueueScan();
        QueueScan();
    }

    private static void QueueScan()
    {
        if (_scanQueued || !Translator.IsSpanish || Application.Current is not { } app) return;
        _scanQueued = true;
        app.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Scan);
    }

    private static void Scan()
    {
        _scanQueued = false;
        if (!Translator.IsSpanish) return;
        foreach (Window w in Application.Current.Windows)
            if (w.IsVisible) Walk(w);
    }

    private static void Walk(DependencyObject d)
    {
        if (d is TextBlock tb) Hook(tb);
        var n = VisualTreeHelper.GetChildrenCount(d);
        for (var i = 0; i < n; i++) Walk(VisualTreeHelper.GetChild(d, i));
    }

    private static void Hook(TextBlock tb)
    {
        var state = States.GetOrCreateValue(tb);
        if (state.Hooked) return;
        state.Hooked = true;
        Seen.Add(new WeakReference<TextBlock>(tb));
        if (Seen.Count % 500 == 0) Seen.RemoveAll(w => !w.TryGetTarget(out _));

        var hasText = tb.ReadLocalValue(TextBlock.TextProperty) != DependencyProperty.UnsetValue
                      || BindingOperations.IsDataBound(tb, TextBlock.TextProperty)
                      || tb.Inlines.Count == 0;
        if (hasText)
        {
            Follow(tb, TextBlock.TextProperty);
            return;
        }

        state.Runs = [];
        Collect(tb.Inlines, state.Runs);
        foreach (var run in state.Runs)
        {
            States.GetOrCreateValue(run);
            Follow(run, Run.TextProperty);
        }
        ApplyPair(state.Runs);
    }

    private static void Follow(DependencyObject d, DependencyProperty text) =>
        BindingOperations.SetBinding(d, WatchProperty, new Binding { Source = d, Path = new PropertyPath(text), Mode = BindingMode.OneWay });

    private static void OnWatched(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (States.TryGetValue(d, out var s)) Apply(d, d is Run ? Run.TextProperty : TextBlock.TextProperty, s);
    }

    private static void Collect(InlineCollection inlines, List<Run> into)
    {
        foreach (var inline in inlines)
        {
            if (inline is Run run) into.Add(run);
            else if (inline is Span span) Collect(span.Inlines, into);
        }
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
        foreach (var weak in Seen.ToList())
        {
            if (!weak.TryGetTarget(out var tb) || !States.TryGetValue(tb, out var s)) continue;
            if (s.Runs is { } runs)
            {
                foreach (var run in runs)
                    if (States.TryGetValue(run, out var rs)) { rs.Fixed = null; Apply(run, Run.TextProperty, rs); }
                ApplyPair(runs);
            }
            else Apply(tb, TextBlock.TextProperty, s);
        }
    }
}
