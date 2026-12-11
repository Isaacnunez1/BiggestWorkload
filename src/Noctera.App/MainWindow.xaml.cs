using System.Globalization;
using System.Windows;
using System.Windows.Data;
using Noctera.App.Theme;

namespace Noctera.App;

public partial class MainWindow : Window
{
    public static readonly IValueConverter EditionText = new Pick("Demo mode", "Noctera Free");
    public static readonly IValueConverter EditionNote = new Pick(
        "Showing a sample PC. Nothing on this one is read or changed.",
        "Pro will add automatic work modes, benchmark history and scheduled care.");

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => MarbleBrush.ImageSource = await Marble.CreateAsync();
        StateChanged += (_, _) =>
            // A borderless window spills past the screen edge when maximised; pull it back in.
            Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
    }

    private void OnMinimise(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximise(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private sealed class Pick(string whenTrue, string whenFalse) : IValueConverter
    {
        public object Convert(object value, Type t, object p, CultureInfo c) => value is true ? whenTrue : whenFalse;
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }
}
