using System.IO;
using System.Windows;
using System.Windows.Input;

namespace IPMessenger;

/// <summary>Offers to install the app. The dialog result is true once it is installed.</summary>
public partial class InstallWindow : Window
{
    readonly Settings settings;
    /// <summary>It cannot be installed here, and the user opens it anyway.</summary>
    public bool OpenAnyway { get; private set; }
    /// <summary>The messages of the original IP Messenger are to be copied when the installed app opens.</summary>
    public bool BringIn => OldBox.IsChecked == true;

    /// <param name="owner">The settings, or null when the app starts.</param>
    public InstallWindow(Settings settings, Window? owner = null)
    {
        InitializeComponent();
        (this.settings, Owner) = (settings, owner);
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        ShowInTaskbar = owner is null;
        // Who has the app already keeps what was chosen there.
        var first = !Installed.IsThere(settings.Port);
        StartBox.IsChecked = first || settings.StartWithWindows;
        if (!first || owner is not null || !File.Exists(OldHistory.DefaultPath)) (OldBox.IsChecked, OldBox.Visibility) = (false, Visibility.Collapsed);
        if (owner is not null) (LaterButton.Content, LaterButton.Visibility) = ("Cancel", Visibility.Visible);
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    void Install_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Installed.Install(settings, DesktopBox.IsChecked == true);
            settings.StartWithWindows = StartBox.IsChecked == true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.Runtime.InteropServices.COMException)
        {
            (Problem.Text, Problem.Visibility) = ($"It could not be installed. {ex.Message}", Visibility.Visible);
            LaterButton.Visibility = Visibility.Visible; // nobody is left without the app
            return;
        }
        DialogResult = true;
    }

    void Later_Click(object sender, RoutedEventArgs e) { OpenAnyway = true; Close(); }
}
