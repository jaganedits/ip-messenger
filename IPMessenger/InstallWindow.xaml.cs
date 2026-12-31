using System.IO;
using System.Windows;
using System.Windows.Input;

namespace IPMessenger;

/// <summary>Offers to install the app. The dialog result is true once it is installed.</summary>
public partial class InstallWindow : Window
{
    readonly Settings settings;
    /// <summary>The user chose not to install, so they are not asked again.</summary>
    public bool Declined { get; private set; }

    /// <param name="owner">The settings, or null when the app starts.</param>
    public InstallWindow(Settings settings, Window? owner = null)
    {
        InitializeComponent();
        (this.settings, Owner) = (settings, owner);
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        ShowInTaskbar = owner is null;
        if (owner is not null) (LaterButton.Content, LaterNote.Visibility) = ("Cancel", Visibility.Collapsed);
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    void Install_Click(object sender, RoutedEventArgs e)
    {
        try { Installed.Install(settings, DesktopBox.IsChecked == true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.Runtime.InteropServices.COMException)
        {
            (Problem.Text, Problem.Visibility) = ($"It could not be installed. {ex.Message}", Visibility.Visible);
            return;
        }
        DialogResult = true;
    }

    void Later_Click(object sender, RoutedEventArgs e) { Declined = true; Close(); }
}
