using System.Windows;
using System.Windows.Input;
using Noctera.App.ViewModels;
using Noctera.Core.Doctor;

namespace Noctera.App.Views;

/// <summary>Step-by-step instructions for a fix the user makes themselves.</summary>
public partial class GuideWindow : Window
{
    public GuideWindow(Guide guide)
    {
        InitializeComponent();
        Title = guide.Title;
        TitleText.Text = guide.Title;
        IntroText.Text = guide.Intro;
        NoteText.Text = guide.Note;
        StepList.ItemsSource = guide.Steps.Select((text, i) => new { Numeral = Format.Numeral(i + 1), Text = text }).ToList();
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
