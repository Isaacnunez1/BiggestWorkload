using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Noctera.Core.Localization;

namespace Noctera.App.Platform;

public enum OverlayCorner { TopLeft, TopRight, BottomLeft, BottomRight }

/// <summary>How big the overlay is. Small fits a big monitor; Large stays readable on a laptop screen.</summary>
public enum OverlaySize { Small, Medium, Large }

/// <summary>
/// The FPS overlay: a small badge in a corner of the screen while a game runs, showing the frame rate and the
/// graphics card's temperature and load. It can't be clicked or focused, so it never gets in the game's way.
/// Shows over games in borderless or windowed mode; exclusive full screen draws over everything.
/// </summary>
public sealed class FpsOverlay
{
    private readonly GameSessionService _sessions;
    private readonly Func<bool> _enabled;
    private readonly Func<OverlayCorner> _corner;
    private readonly Func<OverlaySize> _size;
    private Border? _badge;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private Window? _window;
    private TextBlock? _fps, _fpsUnit, _gpu, _note;
    private DateTime _previewUntil;

    public FpsOverlay(GameSessionService sessions, Func<bool> enabled, Func<OverlayCorner> corner, Func<OverlaySize> size)
    {
        _size = size;
        _sessions = sessions;
        _enabled = enabled;
        _corner = corner;
        _timer.Tick += (_, _) => Update();
        _timer.Start();
    }

    /// <summary>Shows the overlay for a few seconds without a game, so you can see where it sits.</summary>
    public void Preview()
    {
        _previewUntil = DateTime.Now.AddSeconds(6);
        Update();
    }

    private void Update()
    {
        var preview = DateTime.Now < _previewUntil;
        var playing = _sessions.Playing is not null;
        if (!_enabled() || !playing && !preview) { _window?.Hide(); return; }

        _window ??= Create();
        var fps = playing ? _sessions.CurrentFps : 144;
        var gpu = playing ? _sessions.LastReading?.Gpu : new Noctera.Core.Sensors.GpuReading(62, null, null, null, null, 78, null, default);

        _fps!.Text = fps is { } f ? f.ToString("0") : "–";
        var why = playing ? _sessions.NoFpsReason : null;
        _note!.Text = why is null ? "" : Translator.T(why);
        _note.Visibility = why is null ? Visibility.Collapsed : Visibility.Visible;
        _fpsUnit!.Visibility = Visibility.Visible;
        _gpu!.Text = gpu is { TempC: { } t } ? $"GPU {t:0}°C" + (gpu.UsePercent is { } u ? $" · {u:0}%" : "") : Translator.T("Reading…");

        var scale = Scale(_size());
        if (_badge!.LayoutTransform is not ScaleTransform { ScaleX: var x } || x != scale)
            _badge.LayoutTransform = new ScaleTransform(scale, scale);
        Place(_window);
        if (!_window.IsVisible) _window.Show();
    }

    /// <summary>
    /// Small is the size it has always had (the FPS figure about 22 points tall); Medium is a third bigger and
    /// Large nearly twice, so a 14-inch laptop reads it at a glance.
    /// </summary>
    public static double Scale(OverlaySize size) => size switch { OverlaySize.Small => 0.75, OverlaySize.Large => 1.4, _ => 1.0 };

    private void Place(Window w)
    {
        var area = SystemParameters.WorkArea;
        const double margin = 18;
        w.UpdateLayout();
        var width = w.ActualWidth > 0 ? w.ActualWidth : 112;
        var height = w.ActualHeight > 0 ? w.ActualHeight : 45;
        var corner = _corner();
        w.Left = corner is OverlayCorner.TopLeft or OverlayCorner.BottomLeft ? area.Left + margin : area.Right - width - margin;
        w.Top = corner is OverlayCorner.TopLeft or OverlayCorner.TopRight ? area.Top + margin : area.Bottom - height - margin;
    }

    private Window Create()
    {
        var gold = (Brush)Application.Current.FindResource("Gold");
        var goldLight = (Brush)Application.Current.FindResource("GoldLight");
        var serif = (FontFamily)Application.Current.FindResource("Serif");

        _fps = new TextBlock { FontFamily = serif, FontSize = 30, FontWeight = FontWeights.Medium, Foreground = goldLight, VerticalAlignment = VerticalAlignment.Bottom };
        _fpsUnit = new TextBlock { Text = "FPS", FontSize = 11, Foreground = gold, Margin = new Thickness(6, 0, 0, 6), VerticalAlignment = VerticalAlignment.Bottom };
        _gpu = new TextBlock { FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(0xA3, 0x9E, 0x93)), Margin = new Thickness(0, 0, 0, 0) };
        _note = new TextBlock { FontSize = 10.5, Foreground = gold, Margin = new Thickness(0, 3, 0, 0), Visibility = Visibility.Collapsed };

        var mark = new Canvas { Width = 26, Height = 26, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        mark.Children.Add(new Path { Data = Geometry.Parse("M12.65,2.01 A11,11 0 1 0 23.29,16.90 A9.2,9.2 0 1 1 12.65,2.01 Z"), Stroke = gold, StrokeThickness = 1.2 });
        mark.Children.Add(new Path { Data = Geometry.Parse("M19.6,5 L20.05,7.15 L22.2,7.6 L20.05,8.05 L19.6,10.2 L19.15,8.05 L17,7.6 L19.15,7.15 Z"), Fill = goldLight });

        var numbers = new StackPanel();
        var top = new StackPanel { Orientation = Orientation.Horizontal };
        top.Children.Add(_fps);
        top.Children.Add(_fpsUnit);
        numbers.Children.Add(top);
        numbers.Children.Add(_gpu);
        numbers.Children.Add(_note);

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(mark);
        row.Children.Add(numbers);

        var w = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            Topmost = true, ShowInTaskbar = false, ShowActivated = false, Focusable = false, ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight, Title = "Noctera FPS overlay",
            Content = _badge = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xD9, 0x07, 0x07, 0x08)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xC8, 0xB4, 0x8A)), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(14, 8, 18, 10), Child = row,
            },
        };
        w.SourceInitialized += (_, _) =>
        {
            // Clicks pass straight through to the game, and it never takes focus or shows in Alt+Tab.
            var hwnd = new WindowInteropHelper(w).Handle;
            var style = GetWindowLong(hwnd, GwlExStyle);
            SetWindowLong(hwnd, GwlExStyle, style | WsExTransparent | WsExLayered | WsExToolWindow | WsExNoActivate);
        };
        return w;
    }

    private const int GwlExStyle = -20, WsExTransparent = 0x20, WsExLayered = 0x80000, WsExToolWindow = 0x80, WsExNoActivate = 0x08000000;
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int index, int value);
}
