using System.Windows;
using System.Windows.Automation;

namespace IPMessenger;

/// <summary>A short message or question in the app's own look. The one of Windows is always white.</summary>
public partial class MessageWindow : Window
{
    MessageWindow(Window? owner, string text, string title, bool question)
    {
        InitializeComponent();
        Title = title;
        Message.Text = text;
        CloseButton.Content = question ? "No" : "OK";
        YesButton.Visibility = question ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetHelpText(CloseButton, text); // read out together with the button
        owner ??= Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
        // Below a hidden or minimized window it would not be seen.
        if (owner is { IsVisible: true, WindowState: not WindowState.Minimized }) Owner = owner;
        WindowStartupLocation = Owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        ShowInTaskbar = Owner is null;
        Loaded += (_, _) => CloseButton.Focus();
    }

    public static void Show(Window? owner, string text, string title = "IP Messenger") => new MessageWindow(owner, text, title, question: false).ShowDialog();

    /// <summary>True only for a click on Yes.</summary>
    public static bool Ask(Window? owner, string text, string title = "IP Messenger") => new MessageWindow(owner, text, title, question: true).ShowDialog() == true;

    void Yes_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
