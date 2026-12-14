using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Noctera.App.Theme;
using Noctera.Core.Localization;
using Noctera.Core.Recap;

namespace Noctera.App.Views;

/// <summary>
/// Noctera Wrapped as pictures: a wide one (1200 × 675, for Discord and X) and a tall one (1080 × 1920, for stories),
/// on black marble in gold, with the noctera mark and the site's address on both.
/// </summary>
public static class WrappedCard
{
    public const string Site = "isaacnunez1.github.io/Noctera";

    /// <summary>The year's numbers worth showing, best first: only what was measured.</summary>
    public static IReadOnlyList<(string Label, string Value, string Note)> Stats(Wrapped w)
    {
        string T(string s) => Translator.T(s);
        string D(TimeSpan t) => t.TotalHours >= 1 ? $"{t.TotalHours:0} h" : $"{t.TotalMinutes:0} min";
        var list = new List<(string, string, string)>();
        if (w.FpsGain is { } g)
            list.Add((T("FPS GAINED"), $"+{g.To - g.From:0} FPS", $"{g.Game} · {g.From:0} → {g.To:0}"));
        if (w.StartupFasterPercent is { } s && w.Startup is { } st)
            list.Add((T("START-UP"), string.Format(T("{0}% faster"), s.ToString("0")), $"{st.From:0} s → {st.To:0} s"));
        if (w.PlayTime >= TimeSpan.FromMinutes(1))
            list.Add((T("PLAYED"), D(w.PlayTime), w.TopGame is { } top ? string.Format(T("Mostly {0}"), top) : ""));
        if (w.CreativeTime >= TimeSpan.FromMinutes(1))
            list.Add((T("CREATED"), D(w.CreativeTime), w.TopApp is { } app ? string.Format(T("Mostly {0}"), app) : ""));
        if (w.RenderFasterPercent is { } r && w.Render is { } rd)
            list.Add((T("RENDER"), string.Format(T("{0}% faster"), r.ToString("0")), $"{rd.From:0.0} s → {rd.To:0.0} s"));
        if (w.BestFps is { } b && w.FpsGain is null)
            list.Add((T("BEST FPS"), $"{b.Fps:0} FPS", b.Game));
        if (w.BytesFreed > 0) list.Add((T("SPACE FREED"), ViewModels.Format.Bytes(w.BytesFreed), T("by clean up")));
        if (w.Copies > 0) list.Add((T("PROJECT COPIES"), w.Copies.ToString(), T("kept safe")));
        if (w.Changes > 0) list.Add((T("TUNED BY NOCTERA"), w.Changes.ToString(), T("changes, each with an undo")));
        return list;
    }

    public static Task<BitmapSource> RenderWideAsync(Wrapped w) => RenderAsync(w, 1200, 675, false);
    public static Task<BitmapSource> RenderTallAsync(Wrapped w) => RenderAsync(w, 1080, 1920, true);

    private static async Task<BitmapSource> RenderAsync(Wrapped w, int width, int height, bool tall)
    {
        var marble = await Marble.CreateAsync(width * 2, height * 2);
        var card = tall ? Tall(w, marble, width, height) : Wide(w, marble, width, height);
        card.Measure(new Size(width, height));
        card.Arrange(new Rect(0, 0, width, height));
        card.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width * 2, height * 2, 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(card);
        bitmap.Freeze();
        return bitmap;
    }

    private static T R<T>(string key) => (T)Application.Current.FindResource(key);

    private static Grid Frame(ImageSource marble, int width, int height)
    {
        var root = new Grid { Width = width, Height = height, Background = new ImageBrush(marble) { Stretch = Stretch.UniformToFill } };
        root.Children.Add(new Rectangle { Fill = new LinearGradientBrush(Color.FromArgb(0x10, 0, 0, 0), Color.FromArgb(0xA6, 0, 0, 0), 90) });
        root.Children.Add(new Border { Margin = new Thickness(26), BorderBrush = new SolidColorBrush(Color.FromArgb(0x80, 0xC8, 0xB4, 0x8A)), BorderThickness = new Thickness(1) });
        root.Children.Add(new Border { Margin = new Thickness(32), BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 0xC8, 0xB4, 0x8A)), BorderThickness = new Thickness(1) });
        return root;
    }

    private static FrameworkElement Brand(double scale)
    {
        var gold = R<Brush>("Gold");
        var brand = new StackPanel { Orientation = Orientation.Horizontal };
        var mark = new Canvas { Width = 26, Height = 26, VerticalAlignment = VerticalAlignment.Center, LayoutTransform = new ScaleTransform(1.3 * scale, 1.3 * scale) };
        mark.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M12.65,2.01 A11,11 0 1 0 23.29,16.90 A9.2,9.2 0 1 1 12.65,2.01 Z"), Stroke = gold, StrokeThickness = 1 });
        mark.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M19.6,5 L20.05,7.15 L22.2,7.6 L20.05,8.05 L19.6,10.2 L19.15,8.05 L17,7.6 L19.15,7.15 Z"), Fill = R<Brush>("GoldLight") });
        brand.Children.Add(mark);
        brand.Children.Add(new TextBlock
        {
            Text = "N O C T E R A", FontFamily = R<FontFamily>("Serif"), FontSize = 24 * scale, FontWeight = FontWeights.Medium,
            Foreground = R<Brush>("TextBright"), Margin = new Thickness(16 * scale, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
        });
        return brand;
    }

    private static TextBlock Line(string s, double size, string brush, bool serif = false, bool italic = false, double top = 0) => new()
    {
        Text = s, FontSize = size, Foreground = R<Brush>(brush), FontFamily = R<FontFamily>(serif ? "Serif" : "Sans"),
        FontStyle = italic ? FontStyles.Italic : FontStyles.Normal, Margin = new Thickness(0, top, 0, 0), TextWrapping = TextWrapping.Wrap,
    };

    private static TextBlock Eyebrow(string s, double size = 12) => new()
    {
        Text = s, FontFamily = R<FontFamily>("Sans"), FontSize = size, FontWeight = FontWeights.SemiBold, Foreground = R<Brush>("Gold"), Margin = new Thickness(0, 0, 0, 8),
    };

    private static FrameworkElement Footer(double size)
    {
        var footer = new DockPanel();
        var made = Line(Translator.T("Made with Noctera"), size, "Muted");
        DockPanel.SetDock(made, Dock.Right);
        footer.Children.Add(made);
        footer.Children.Add(Line(Site, size, "GoldLight"));
        return footer;
    }

    private static FrameworkElement Wide(Wrapped w, ImageSource marble, int width, int height)
    {
        var root = Frame(marble, width, height);
        var content = new DockPanel { Margin = new Thickness(76, 64, 76, 58) };
        root.Children.Add(content);

        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 30) };
        DockPanel.SetDock(top, Dock.Top);
        var stamp = Eyebrow(string.Format(Translator.T("WRAPPED {0}"), w.Year));
        stamp.HorizontalAlignment = HorizontalAlignment.Right;
        DockPanel.SetDock(stamp, Dock.Right);
        top.Children.Add(stamp);
        top.Children.Add(Brand(1));
        content.Children.Add(top);

        var bottom = new StackPanel { Margin = new Thickness(0, 26, 0, 0) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        bottom.Children.Add(new Border { BorderBrush = new SolidColorBrush(Color.FromArgb(0x4D, 0xC8, 0xB4, 0x8A)), BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 0, 0, 16) });
        bottom.Children.Add(Footer(15));
        content.Children.Add(bottom);

        var middle = new Grid();
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.05, GridUnitType.Star) });
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 40, 0) };
        left.Children.Add(Eyebrow(string.Format(Translator.T("YOUR {0} ON THIS PC"), w.Year)));
        left.Children.Add(Line(Translator.T(w.Persona.Title), 66, "GoldLight", serif: true, italic: true));
        left.Children.Add(Line(Translator.T(w.Persona.Line), 19, "Body", top: 8));
        middle.Children.Add(left);

        var stats = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (label, value, note) in Stats(w).Take(4))
        {
            var cell = new StackPanel { Margin = new Thickness(0, 10, 18, 10) };
            cell.Children.Add(Eyebrow(label, 11));
            cell.Children.Add(new TextBlock { Text = value, FontFamily = R<FontFamily>("Serif"), FontSize = 32, Foreground = R<Brush>("TextBright"), TextTrimming = TextTrimming.CharacterEllipsis });
            cell.Children.Add(new TextBlock { Text = note, FontSize = 13, Foreground = R<Brush>("Muted"), TextTrimming = TextTrimming.CharacterEllipsis });
            stats.Children.Add(cell);
        }
        Grid.SetColumn(stats, 1);
        middle.Children.Add(stats);
        content.Children.Add(middle);
        return root;
    }

    private static FrameworkElement Tall(Wrapped w, ImageSource marble, int width, int height)
    {
        var root = Frame(marble, width, height);
        var content = new DockPanel { Margin = new Thickness(90, 110, 90, 100) };
        root.Children.Add(content);

        var top = new StackPanel { Margin = new Thickness(0, 0, 0, 40) };
        DockPanel.SetDock(top, Dock.Top);
        top.Children.Add(Brand(1.4));
        var stamp = Eyebrow(string.Format(Translator.T("WRAPPED {0}"), w.Year), 20);
        stamp.Margin = new Thickness(0, 56, 0, 0);
        top.Children.Add(stamp);
        top.Children.Add(Line(Translator.T(w.Persona.Title), 116, "GoldLight", serif: true, italic: true, top: 14));
        top.Children.Add(Line(Translator.T(w.Persona.Line), 32, "Body", top: 12));
        content.Children.Add(top);

        var bottom = new StackPanel { Margin = new Thickness(0, 30, 0, 0) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        bottom.Children.Add(new Border { BorderBrush = new SolidColorBrush(Color.FromArgb(0x4D, 0xC8, 0xB4, 0x8A)), BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 0, 0, 26) });
        bottom.Children.Add(Footer(24));
        content.Children.Add(bottom);

        var stats = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var (label, value, note) in Stats(w).Take(5))
        {
            var cell = new StackPanel { Margin = new Thickness(0, 0, 0, 44) };
            cell.Children.Add(Eyebrow(label, 19));
            cell.Children.Add(new TextBlock { Text = value, FontFamily = R<FontFamily>("Serif"), FontSize = 72, Foreground = R<Brush>("TextBright"), TextTrimming = TextTrimming.CharacterEllipsis });
            cell.Children.Add(new TextBlock { Text = note, FontSize = 24, Foreground = R<Brush>("Muted"), TextTrimming = TextTrimming.CharacterEllipsis });
            stats.Children.Add(cell);
        }
        content.Children.Add(stats);
        return root;
    }
}

/// <summary>Both Wrapped pictures side by side, with one-click copies for Discord and a save of both.</summary>
public sealed class WrappedWindow : Window
{
    private readonly TextBlock _note;

    public WrappedWindow(BitmapSource wide, BitmapSource tall, int year, bool demo)
    {
        Title = "Noctera Wrapped";
        Width = 1060;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        FontFamily = (FontFamily)FindResource("Sans");
        Foreground = (Brush)FindResource("Text");

        _note = new TextBlock { Style = (Style)FindResource("BodyText"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 18, 0),
            Text = Translator.T("The wide one fits Discord and X; the tall one fits stories.") };

        Button Btn(string text, string style, Action click, string name)
        {
            var b = new Button { Content = Translator.T(text), Style = (Style)FindResource(style), Margin = new Thickness(10, 0, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetName(b, name);
            b.Click += (_, _) => click();
            return b;
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Btn("CLOSE", "OutlineButton", Close, "Close Wrapped"));
        buttons.Children.Add(Btn("SAVE BOTH", "OutlineButton", () => Save(wide, tall, year, demo), "Save Wrapped"));
        buttons.Children.Add(Btn("COPY STORY", "OutlineButton", () => Copy(tall), "Copy tall Wrapped"));
        buttons.Children.Add(Btn("COPY FOR DISCORD", "PrimaryButton", () => Copy(wide), "Copy Wrapped"));
        DockPanel.SetDock(buttons, Dock.Right);
        var footer = new DockPanel { Margin = new Thickness(0, 18, 0, 0) };
        footer.Children.Add(buttons);
        footer.Children.Add(_note);

        var pictures = new Grid();
        pictures.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pictures.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Border Pic(BitmapSource img, double? height = null) => new()
        {
            BorderBrush = (Brush)FindResource("HairlineStrong"), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Top,
            Child = new Image { Source = img, Stretch = Stretch.Uniform, Height = height ?? double.NaN },
        };
        pictures.Children.Add(Pic(wide));
        var tallPic = Pic(tall, 448);
        tallPic.Margin = new Thickness(18, 0, 0, 0);
        Grid.SetColumn(tallPic, 1);
        pictures.Children.Add(tallPic);

        var stack = new StackPanel { Margin = new Thickness(28, 24, 28, 24) };
        stack.Children.Add(new TextBlock { Text = string.Format(Translator.T("YOUR {0}, WRAPPED"), year), Style = (Style)FindResource("Eyebrow"), Margin = new Thickness(0, 0, 0, 14) });
        stack.Children.Add(pictures);
        stack.Children.Add(footer);

        Content = new Border
        {
            Background = (Brush)FindResource("PanelSolid"), BorderBrush = (Brush)FindResource("HairlineStrong"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4), Margin = new Thickness(16), Child = stack,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 40, ShadowDepth = 0, Opacity = 0.7, Color = Colors.Black },
        };
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed) DragMove(); };
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
    }

    private void Copy(BitmapSource image)
    {
        try
        {
            Clipboard.SetImage(image);
            _note.Text = Translator.T("Copied. Paste it into Discord with Ctrl+V.");
        }
        catch (System.Runtime.InteropServices.COMException) { _note.Text = Translator.T("Couldn't copy right now. Try again, or save it."); }
    }

    private void Save(BitmapSource wide, BitmapSource tall, int year, bool demo)
    {
        var folder = demo
            ? System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"Noctera-demo-{Environment.ProcessId}", "Pictures")
            : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Noctera");
        var wideFile = System.IO.Path.Combine(folder, $"Noctera Wrapped {year}.png");
        var tallFile = System.IO.Path.Combine(folder, $"Noctera Wrapped {year} story.png");
        try
        {
            PcCard.SavePng(wide, wideFile);
            PcCard.SavePng(tall, tallFile);
            _note.Text = Translator.T("Saved to Pictures › Noctera.");
            if (!demo) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{wideFile}\"") { UseShellExecute = true });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _note.Text = Translator.T("Couldn't save it:") + " " + e.Message; }
    }
}
