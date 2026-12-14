using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Noctera.Core.Localization;

namespace Noctera.App.Views;

/// <summary>Shows the Hallmark or the weekly recap, with Copy (for pasting into Discord) and Save.</summary>
public sealed class PcCardWindow : Window
{
    private readonly BitmapSource _image;
    private readonly TextBlock _note;
    private readonly string _kind;

    /// <param name="kind">"Hallmark" or "Weekly recap": the window's title, the file's name and the buttons' names.</param>
    public PcCardWindow(BitmapSource image, bool demo, string kind = "Hallmark", string heading = "YOUR HALLMARK")
    {
        _image = image;
        _kind = kind;
        Title = kind;
        Width = 760;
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
            Text = Translator.T("Copy it and paste straight into Discord, or save it as a picture.") };

        Button Btn(string text, string style, RoutedEventHandler click, string name)
        {
            var b = new Button { Content = Translator.T(text), Style = (Style)FindResource(style), Margin = new Thickness(10, 0, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetName(b, name);
            b.Click += click;
            return b;
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Btn("CLOSE", "OutlineButton", (_, _) => Close(), $"Close {kind}"));
        buttons.Children.Add(Btn("SAVE", "OutlineButton", (_, _) => Save(demo), $"Save {kind}"));
        buttons.Children.Add(Btn("COPY IMAGE", "PrimaryButton", (_, _) => Copy(), $"Copy {kind}"));
        DockPanel.SetDock(buttons, Dock.Right);

        var footer = new DockPanel { Margin = new Thickness(0, 18, 0, 0) };
        footer.Children.Add(buttons);
        footer.Children.Add(_note);

        var stack = new StackPanel { Margin = new Thickness(28, 24, 28, 24) };
        stack.Children.Add(new TextBlock { Text = Translator.T(heading), Style = (Style)FindResource("Eyebrow"), Margin = new Thickness(0, 0, 0, 14) });
        stack.Children.Add(new Border
        {
            BorderBrush = (Brush)FindResource("HairlineStrong"), BorderThickness = new Thickness(1),
            Child = new Image { Source = image, Stretch = Stretch.Uniform },
        });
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

    private void Copy()
    {
        try
        {
            Clipboard.SetImage(_image);
            _note.Text = Translator.T("Copied. Paste it into Discord with Ctrl+V.");
        }
        catch (System.Runtime.InteropServices.COMException) { _note.Text = Translator.T("Couldn't copy right now. Try again, or save it."); }
    }

    private void Save(bool demo)
    {
        var folder = demo
            ? System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"Noctera-demo-{Environment.ProcessId}", "Pictures")
            : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Noctera");
        var file = System.IO.Path.Combine(folder, $"{_kind} {DateTime.Now:yyyy-MM-dd HH.mm}.png");
        try
        {
            PcCard.SavePng(_image, file);
            _note.Text = string.Format(Translator.T("Saved to Pictures › Noctera."), file);
            if (!demo) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _note.Text = Translator.T("Couldn't save it:") + " " + e.Message; }
    }
}
