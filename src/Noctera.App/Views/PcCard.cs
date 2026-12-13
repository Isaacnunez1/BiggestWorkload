using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Noctera.App.Theme;
using Noctera.Core.Hardware;
using Noctera.Core.Localization;
using Noctera.Core.Sensors;

namespace Noctera.App.Views;

/// <summary>What goes on a PC Card: the main parts, and a few things Noctera measured.</summary>
public sealed record PcCardData(string Cpu, string CpuNote, string Gpu, string GpuNote,
    IReadOnlyList<(string Label, string Value, string Note)> Specs, IReadOnlyList<(string Label, string Value)> Highlights, DateTime Date)
{
    /// <summary>The word in the top right corner.</summary>
    public string Stamp { get; init; } = "PC CARD";

    /// <summary>The same card for the week: the time played large, then what Noctera did.</summary>
    public static PcCardData FromRecap(Noctera.Core.Recap.WeeklyRecap r)
    {
        string T(string s) => Translator.T(s);
        string D(TimeSpan t) => ViewModels.Format.Duration(t);
        var headline = r.PlayTime > TimeSpan.Zero ? string.Format(T("{0} of play"), D(r.PlayTime))
            : r.FocusTime >= TimeSpan.FromMinutes(1) ? string.Format(T("{0} in focus"), D(r.FocusTime))
            : T("A calm week");
        var sub = r.TopGame is { } g ? string.Format(T("Mostly {0}"), g) : T("Your PC, looked after");
        var subNote = r.Sessions == 0 ? "" : r.Sessions == 1 ? T("1 session") : string.Format(T("{0} sessions"), r.Sessions);
        var specs = new List<(string, string, string)>
        {
            (T("SPACE FREED"), r.BytesFreed > 0 ? ViewModels.Format.Bytes(r.BytesFreed) : "–", T("by clean up")),
            (T("CHANGES"), r.Changes.ToString(), T("each with an undo")),
            (T("PROJECT COPIES"), r.Copies.ToString(), T("kept safe")),
            (T("FOCUS TIME"), r.FocusTime >= TimeSpan.FromMinutes(1) ? D(r.FocusTime) : "–", T("in work mode")),
        };
        var highlights = new List<(string, string)>
        {
            (T("BEST FPS"), r.BestFps is { } fps ? $"{r.BestFpsGame} · {fps:0} FPS" : "–"),
            (T("HEAT"), r.Sessions == 0 ? "–" : r.HotSessions == 0 ? T("Cool all week") : r.HotSessions == 1 ? T("1 hot session") : string.Format(T("{0} hot sessions"), r.HotSessions)),
            (T("THE WEEK"), $"{r.From.LocalDateTime:d MMM} – {r.To.LocalDateTime:d MMM yyyy}"),
        };
        return new PcCardData(sub, subNote, headline, "", specs, highlights, DateTime.Today) { Stamp = T("THE WEEK") };
    }

    public static PcCardData From(HardwareProfile p, IReadOnlyList<GameSession> games, int changes)
    {
        string T(string s) => Translator.T(s);
        var gpu = p.PrimaryGpu;
        var mem = p.Memory;
        var display = p.Displays.FirstOrDefault(d => d.IsPrimary) ?? p.Displays.FirstOrDefault();
        var totalBytes = p.Drives.Sum(d => d.SizeBytes);
        var specs = new List<(string, string, string)>
        {
            (T("MEMORY"), $"{mem.TotalGb:0} GB {mem.Type}".Trim(), mem.ConfiguredMts > 0 ? $"{mem.ConfiguredMts} MT/s" : ""),
            (T("STORAGE"), ViewModels.Format.Bytes(totalBytes), p.Drives.Count == 1 ? T("1 drive") : string.Format(T("{0} drives"), p.Drives.Count)),
            (T("DISPLAY"), display is null ? "–" : $"{display.MaxHz} Hz", display is null ? "" : $"{display.Width} × {display.Height}"),
        };
        var highlights = new List<(string, string)>();
        var best = games.Where(g => g.Frames is not null).OrderByDescending(g => g.Frames!.AvgFps).FirstOrDefault();
        if (best is not null) highlights.Add((T("BEST GAME"), $"{best.Game} · {best.Frames!.AvgFps:0} FPS"));
        else if (games.Count > 0) highlights.Add((T("GAMES PLAYED"), games.Count.ToString()));
        if (changes > 0) highlights.Add((T("TUNED BY NOCTERA"), changes == 1 ? T("1 change") : string.Format(T("{0} changes"), changes)));
        highlights.Add((T("CARD MADE"), DateTime.Today.ToString("d MMM yyyy")));

        return new PcCardData(
            ViewModels.Format.CpuName(p.Cpu.Name), p.Cpu.Cores > 0 ? string.Format(T("{0} cores · {1} threads"), p.Cpu.Cores, p.Cpu.Threads) : "",
            gpu is null ? T("Graphics not found") : ViewModels.Format.GpuName(gpu.Name), gpu?.Vendor.ToString() ?? "",
            specs, highlights, DateTime.Today);
    }
}

/// <summary>Draws the PC Card: 1200 × 675 on black marble, in gold, sized for Discord and phones.</summary>
public static class PcCard
{
    public const int Width = 1200, Height = 675;

    public static async Task<BitmapSource> RenderAsync(PcCardData data)
    {
        var marble = await Marble.CreateAsync(Width * 2, Height * 2);
        var card = Build(data, marble);
        card.Measure(new Size(Width, Height));
        card.Arrange(new Rect(0, 0, Width, Height));
        card.UpdateLayout();
        var bitmap = new RenderTargetBitmap(Width * 2, Height * 2, 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(card);
        bitmap.Freeze();
        return bitmap;
    }

    public static void SavePng(BitmapSource image, string file)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(file);
        encoder.Save(stream);
    }

    private static T R<T>(string key) => (T)Application.Current.FindResource(key);

    private static FrameworkElement Build(PcCardData d, ImageSource marble)
    {
        var gold = R<Brush>("Gold");
        var goldLight = R<Brush>("GoldLight");
        var bright = R<Brush>("TextBright");
        var muted = R<Brush>("Muted");
        var serif = R<FontFamily>("Serif");
        var sans = R<FontFamily>("Sans");

        TextBlock Text(string s, double size, Brush brush, FontFamily? font = null, FontStyle? style = null, double spacing = 0) => new()
        {
            Text = s, FontSize = size, Foreground = brush, FontFamily = font ?? sans, FontStyle = style ?? FontStyles.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        TextBlock Eyebrow(string s) => new() { Text = s, FontFamily = sans, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = gold, Margin = new Thickness(0, 0, 0, 8) };

        var root = new Grid { Width = Width, Height = Height, Background = new ImageBrush(marble) { Stretch = Stretch.UniformToFill } };
        root.Children.Add(new Rectangle
        {
            Fill = new LinearGradientBrush(Color.FromArgb(0x10, 0, 0, 0), Color.FromArgb(0x99, 0, 0, 0), 90),
        });
        // Double gold frame.
        root.Children.Add(new Border { Margin = new Thickness(26), BorderBrush = new SolidColorBrush(Color.FromArgb(0x80, 0xC8, 0xB4, 0x8A)), BorderThickness = new Thickness(1) });
        root.Children.Add(new Border { Margin = new Thickness(32), BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 0xC8, 0xB4, 0x8A)), BorderThickness = new Thickness(1) });

        var content = new DockPanel { Margin = new Thickness(76, 66, 76, 60), LastChildFill = true };
        root.Children.Add(content);

        // Top: the mark and the name, the date on the right.
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 44) };
        DockPanel.SetDock(top, Dock.Top);
        var stamp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
        stamp.Children.Add(new TextBlock { Text = d.Stamp, FontFamily = sans, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = gold, HorizontalAlignment = HorizontalAlignment.Right });
        DockPanel.SetDock(stamp, Dock.Right);
        top.Children.Add(stamp);
        var brand = new StackPanel { Orientation = Orientation.Horizontal };
        var mark = new Canvas { Width = 26, Height = 26, VerticalAlignment = VerticalAlignment.Center, LayoutTransform = new ScaleTransform(1.3, 1.3) };
        mark.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M12.65,2.01 A11,11 0 1 0 23.29,16.90 A9.2,9.2 0 1 1 12.65,2.01 Z"), Stroke = gold, StrokeThickness = 1 });
        mark.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M19.6,5 L20.05,7.15 L22.2,7.6 L20.05,8.05 L19.6,10.2 L19.15,8.05 L17,7.6 L19.15,7.15 Z"), Fill = goldLight });
        brand.Children.Add(mark);
        brand.Children.Add(new TextBlock { Text = "N O C T E R A", FontFamily = serif, FontSize = 24, FontWeight = FontWeights.Medium, Foreground = bright, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        top.Children.Add(brand);
        content.Children.Add(top);

        // Bottom: what Noctera measured, under a hairline.
        var bottom = new Grid { Margin = new Thickness(0, 34, 0, 0) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        var line = new Border { BorderBrush = new SolidColorBrush(Color.FromArgb(0x4D, 0xC8, 0xB4, 0x8A)), BorderThickness = new Thickness(0, 1, 0, 0) };
        var highlights = new UniformGrid(d.Highlights.Count, 1);
        foreach (var (label, value) in d.Highlights)
        {
            var cell = new StackPanel { Margin = new Thickness(0, 22, 24, 0) };
            cell.Children.Add(Eyebrow(label));
            cell.Children.Add(Text(value, 22, goldLight, serif));
            highlights.Children.Add(cell);
        }
        bottom.Children.Add(line);
        bottom.Children.Add(highlights);
        content.Children.Add(bottom);

        // Middle: processor and graphics large, then memory, storage and display.
        var middle = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        middle.Children.Add(Text(d.Gpu, 58, bright, serif));
        var cpuLine = new TextBlock { FontFamily = serif, FontSize = 34, Foreground = goldLight, FontStyle = FontStyles.Italic, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        cpuLine.Inlines.Add(d.Cpu);
        if (d.CpuNote.Length > 0) cpuLine.Inlines.Add(new System.Windows.Documents.Run("   " + d.CpuNote) { FontFamily = sans, FontStyle = FontStyles.Normal, FontSize = 15, Foreground = muted });
        middle.Children.Add(cpuLine);
        var specs = new UniformGrid(d.Specs.Count, 1) { Margin = new Thickness(0, 40, 0, 0) };
        foreach (var (label, value, note) in d.Specs)
        {
            var cell = new StackPanel { Margin = new Thickness(0, 0, 24, 0) };
            cell.Children.Add(Eyebrow(label));
            cell.Children.Add(Text(value, 26, bright, serif));
            cell.Children.Add(Text(note, 13, muted));
            specs.Children.Add(cell);
        }
        middle.Children.Add(specs);
        content.Children.Add(middle);
        return root;
    }

    private sealed class UniformGrid : System.Windows.Controls.Primitives.UniformGrid
    {
        public UniformGrid(int columns, int rows) { Columns = columns; Rows = rows; }
    }
}
