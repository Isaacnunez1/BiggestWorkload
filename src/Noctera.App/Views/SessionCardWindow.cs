using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Noctera.App.Platform;
using Noctera.Core.Localization;
using Noctera.Core.Recap;

namespace Noctera.App.Views;

/// <summary>
/// A small card by the clock when a game or a work session ends, or when Afina has something worth a look (a new game,
/// a setting a game's update undid, a lower grade). It fades away on its own; clicking it opens the page it is about.
/// </summary>
public sealed class SessionCardWindow : Window
{
    private static SessionCardWindow? _shown;
    private readonly DispatcherTimer _timer;

    /// <param name="open">What clicking the card does.</param>
    /// <param name="action">An optional button, such as "PUT BACK", with what it does.</param>
    public SessionCardWindow(SessionCard card, Action open, (string Label, Action Run)? action = null, int seconds = 14)
    {
        Title = "Afina by Noctera";
        Width = 380;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        FontFamily = (FontFamily)FindResource("Sans");
        Foreground = (Brush)FindResource("Text");
        System.Windows.Automation.AutomationProperties.SetName(this, "Afina card");

        var stack = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        var close = new Button { Content = "×", Style = (Style)FindResource("LinkButton"), FontSize = 18, Padding = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        System.Windows.Automation.AutomationProperties.SetName(close, "Close card");
        close.Click += (_, e) => { e.Handled = true; Close(); };
        DockPanel.SetDock(close, Dock.Right);
        var top = new DockPanel();
        top.Children.Add(close);
        top.Children.Add(new TextBlock { Text = Translator.T(card.Eyebrow) + "  ·  AFINA BY NOCTERA", Style = (Style)FindResource("Eyebrow"), Foreground = (Brush)FindResource("Gold"), VerticalAlignment = VerticalAlignment.Center });
        stack.Children.Add(top);
        var title = new TextBlock { Text = card.Title, FontFamily = (FontFamily)FindResource("Serif"), FontSize = 28, Foreground = (Brush)FindResource("TextBright"), Margin = new Thickness(0, 6, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        System.Windows.Automation.AutomationProperties.SetName(title, "Card title: " + card.Title);
        stack.Children.Add(title);
        stack.Children.Add(new TextBlock { Text = Translator.T(card.Subtitle), Style = (Style)FindResource("BodyText"), FontSize = 12, Margin = new Thickness(0, 0, 0, 12) });

        if (card.Stats.Count > 0)
        {
            var grid = new UniformGrid { Columns = card.Stats.Count <= 4 ? card.Stats.Count : 3, Margin = new Thickness(0, 0, 0, 4) };
            foreach (var s in card.Stats)
            {
                var cell = new StackPanel { Margin = new Thickness(0, 0, 10, 8) };
                cell.Children.Add(new TextBlock { Text = s.Value, FontSize = 24, FontWeight = FontWeights.Light, Foreground = (Brush)FindResource("TextBright") });
                cell.Children.Add(new TextBlock { Text = Translator.T(s.Label), Style = (Style)FindResource("Eyebrow"), FontSize = 9, TextWrapping = TextWrapping.Wrap });
                if (s.Change is { } change)
                    cell.Children.Add(new TextBlock { Text = Translator.T(change), FontSize = 11, Margin = new Thickness(0, 2, 0, 0),
                        Foreground = (Brush)FindResource(s.Good ? "Sage" : "Amber") });
                System.Windows.Automation.AutomationProperties.SetName(cell, $"{s.Value} {s.Label}{(s.Change is null ? "" : ", " + s.Change)}");
                grid.Children.Add(cell);
            }
            stack.Children.Add(grid);
        }
        if (card.Note is { } note)
        {
            var text = new TextBlock { Text = Translator.T(note), Foreground = (Brush)FindResource("GoldLight"), FontFamily = (FontFamily)FindResource("Serif"), FontStyle = FontStyles.Italic, FontSize = 16, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetName(text, note);
            stack.Children.Add(text);
        }
        if (action is { } a)
        {
            var button = new Button { Content = Translator.T(a.Label), Style = (Style)FindResource("PrimaryButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0), MinWidth = 120 };
            System.Windows.Automation.AutomationProperties.SetName(button, a.Label);
            button.Click += (_, e) => { e.Handled = true; a.Run(); Close(); };
            stack.Children.Add(button);
        }

        Content = new Border
        {
            Background = (Brush)FindResource("PanelSolid"), BorderBrush = (Brush)FindResource("HairlineStrong"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4), Margin = new Thickness(16), Child = stack, Cursor = Cursors.Hand,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 36, ShadowDepth = 0, Opacity = 0.75, Color = Colors.Black },
        };
        MouseLeftButtonUp += (_, _) => { open(); Close(); };

        // Stays while the pointer is on it; goes a while after it leaves.
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        _timer.Tick += (_, _) => FadeOut();
        MouseEnter += (_, _) => _timer.Stop();
        MouseLeave += (_, _) => { _timer.Interval = TimeSpan.FromSeconds(5); _timer.Start(); };
        Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - ActualWidth - 4;
            Top = area.Bottom - ActualHeight - 4;
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
            _timer.Start();
        };
        Closed += (_, _) => _timer.Stop();
    }

    private void FadeOut()
    {
        _timer.Stop();
        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(400));
        fade.Completed += (_, _) => Close();
        BeginAnimation(OpacityProperty, fade);
    }

    private static readonly Queue<(SessionCard, Action, (string, Action)?, int)> Waiting = new();

    /// <summary>Shows a card; one already on screen goes first, and this one follows when it closes.</summary>
    public static void Show(SessionCard card, Action open, (string Label, Action Run)? action = null, int seconds = 14)
    {
        if (_shown is not null) { Waiting.Enqueue((card, open, action, seconds)); return; }
        _shown = new SessionCardWindow(card, open, action, seconds);
        _shown.Closed += (_, _) =>
        {
            _shown = null;
            if (Waiting.TryDequeue(out var next)) Show(next.Item1, next.Item2, next.Item3, next.Item4);
        };
        ScreenTranslator.Watch(_shown);
        _shown.Show();
    }
}
