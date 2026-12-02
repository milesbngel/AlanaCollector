using System.Windows;
using System.Windows.Input;

namespace Alana;

public partial class HelpWindow : Window
{
    internal HelpWindow() => InitializeComponent();

    private void CloseHelp(object sender, RoutedEventArgs e) => Close();

    private void HandleHelpKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;
        e.Handled = true;
        Close();
    }
}
