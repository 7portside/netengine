using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace NetEngine.App.Views;

public partial class ConfirmWindow : Window
{
    public ConfirmWindow()
    {
        InitializeComponent();
    }

    public static bool Ask(Window owner, string title, string message, string confirmText, bool danger = false)
    {
        var window = new ConfirmWindow { Owner = owner };
        window.TitleText.Text = title;
        window.MessageText.Text = message;
        window.ConfirmButton.Content = confirmText;

        if (danger)
        {
            window.ConfirmButton.Style = (Style)window.FindResource("DangerButtonStyle");
            window.ConfirmButton.Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x1E, 0x24));
            window.ConfirmButton.BorderBrush = new SolidColorBrush(Color.FromRgb(0x6E, 0x30, 0x38));
            window.ConfirmButton.Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
            window.IconBadge.Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x1E, 0x24));
            window.IconGlyph.Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
        }
        else
        {
            window.ConfirmButton.Background = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
            window.ConfirmButton.BorderBrush = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
            window.ConfirmButton.Foreground = new SolidColorBrush(Color.FromRgb(0x05, 0x13, 0x20));
        }

        return window.ShowDialog() == true;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            e.Handled = true;
        }
    }
}
