using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace Oxide.Patcher.Ui;

public partial class MessageDialog : Window
{
    public MessageDialog()
    {
        InitializeComponent();
        DarkTitleBar.Apply(this);
    }

    public static async Task<bool> ShowAsync(
        Window owner,
        string message,
        string title = "Oxide Patcher",
        bool error = false,
        bool confirm = false)
    {
        MessageDialog dialog = new();
        dialog.TitleText.Text = title;
        dialog.MessageText.Text = message;
        dialog.TitleText.Foreground = error ? new SolidColorBrush(Color.Parse("#F75464")) : new SolidColorBrush(Color.Parse("#E7E9ED"));
        dialog.CancelButton.IsVisible = confirm;
        dialog.OkButton.Content = confirm ? "Yes" : "OK";
        return await dialog.ShowDialog<bool>(owner);
    }

    private void OkButton_Click(object? sender, RoutedEventArgs e) => Close(true);

    private void CancelButton_Click(object? sender, RoutedEventArgs e) => Close(false);
}
