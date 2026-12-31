using System.IO;
using System.Windows;

namespace IPMessenger;

public partial class SettingsWindow : Window
{
    readonly Settings settings;
    readonly Func<string, Task<string>> bringIn;
    byte[]? picture;

    /// <param name="groups">Groups that are already in use.</param>
    /// <param name="bringIn">Copies the messages of this old database and says what happened.</param>
    public SettingsWindow(Settings settings, IEnumerable<string> groups, Func<string, Task<string>> bringIn)
    {
        InitializeComponent();
        this.settings = settings;
        this.bringIn = bringIn;
        GroupBox.ItemsSource = groups.ToList();
        ShowPicture(settings.Picture);
        MaxHeight = SystemParameters.WorkArea.Height;
        ThemeBox.SelectedValue = settings.Theme;
        ByGroupBox.IsChecked = settings.ByGroup;
        OfflineBox.IsChecked = settings.ListOffline;
        AddressBox.IsChecked = settings.ShowAddress;
        HotkeyBox.IsChecked = settings.Hotkey != "";
        LetterBox.Text = settings.Hotkey == "" ? "M" : settings.Hotkey;
        HideTextBox.IsChecked = settings.HideText;
        SoundFileBox.Text = settings.SoundFile;
        SealBox.IsChecked = settings.Seal;
        OpenedBox.IsChecked = settings.TellOpened;
        LockBox.IsChecked = settings.AwayWhenLocked;
        ExtraBox.Text = string.Join(Environment.NewLine, settings.ExtraAddresses);
        AdvancedBox.IsExpanded = settings.ExtraAddresses.Length > 0;
        PortNote.Text = $"For your IT person: a firewall between the offices must let port {settings.Port} through, UDP and TCP, and also {settings.Port + 1} for people who use the original too.";
        BesideBox.IsChecked = settings.Beside;
        KeepBox.IsChecked = settings.KeepHistory;
        AutoSaveBox.IsChecked = settings.AutoSave;
        MegabytesBox.Text = settings.AutoSaveMB.ToString();
        FolderBox.Text = settings.SaveFolder;
        NameBox.Text = settings.Name;
        GroupBox.Text = settings.Group;
        PopUpBox.IsChecked = settings.PopUp;
        SoundBox.IsChecked = settings.Sound;
        StartBox.IsChecked = settings.StartWithWindows;
        IdleBox.IsChecked = settings.AwayAfterMinutes > 0;
        MinutesBox.Text = (settings.AwayAfterMinutes > 0 ? settings.AwayAfterMinutes : 10).ToString();
        AwayBox.Text = string.Join(Environment.NewLine, settings.AwayMessages);
        UpdatesBox.IsChecked = settings.CheckUpdates;
        if (Installed.Here(settings.Port)) InstallRow.Visibility = Visibility.Collapsed;
        ShowUpdate();
        ContentRendered += (_, _) => { if (ShowAbout) Tabs.SelectedItem = AboutTab; if (UpdateNow) Update_Click(this, new()); }; // Loaded can come twice
        SourceInitialized += (_, _) => Look.PaintTitle(this);
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
        // Everything saves by itself: a switch or choice at once, a text when the user goes on to something else in this window.
        RoutedEventHandler switched = (_, e) => { if (e.OriginalSource is System.Windows.Controls.CheckBox) Store(); };
        AddHandler(System.Windows.Controls.Primitives.ToggleButton.CheckedEvent, switched);
        AddHandler(System.Windows.Controls.Primitives.ToggleButton.UncheckedEvent, switched);
        ThemeBox.SelectionChanged += (_, _) => Store();
        LostKeyboardFocus += (_, e) => { if (e.OriginalSource is System.Windows.Controls.TextBox && e.NewFocus is not null) Store(); };
        Closing += (_, e) =>
        {
            if (Store() is not { } wrong) return;
            Tabs.SelectedItem = wrong.Tab;
            if (wrong.Box == ExtraBox) AdvancedBox.IsExpanded = true;
            e.Cancel = !MessageWindow.Ask(this, $"{wrong.Why}\n\nClose without this change?", Title);
            if (e.Cancel) Dispatcher.BeginInvoke(() => wrong.Box.Focus()); // once the page is shown
        };
        Closed += (_, _) => closed.Cancel();
    }

    void ShowPicture(byte[]? data)
    {
        PictureBrush.ImageSource = Pictures.Face(picture = data);
        NoPictureButton.IsEnabled = data is not null;
    }

    /// <summary>Without a picture, others see the first letter of the name.</summary>
    void Name_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) =>
        You.DataContext = new Conversation(new Peer("", "", NameBox.Text, "", new(System.Net.IPAddress.None, 0), true, true, true), online: false);

    void Tabs_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != Tabs) return;
        (Tabs.Template.FindName("Scroller", Tabs) as System.Windows.Controls.ScrollViewer)?.ScrollToTop(); // all pages share it
    }

    void Link_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e) { e.Handled = true; Links.Open(e.Uri); }

    void Picture_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Your picture", Filter = "Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var window = new FaceWindow(Pictures.Open(dialog.FileName)) { Owner = this };
            if (window.ShowDialog() != true) return;
            ShowPicture(window.Face);
            Store();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageWindow.Show(this, ex.Message, Title); }
    }

    void NoPicture_Click(object sender, RoutedEventArgs e) { ShowPicture(null); Store(); }

    void InstallApp_Click(object sender, RoutedEventArgs e)
    {
        if (new InstallWindow(settings, this).ShowDialog() != true) return;
        InstallNote.Text = "Installed. Open it from the Start menu the next time.";
        InstallAppButton.Visibility = Visibility.Collapsed;
    }

    async void Old_Click(object sender, RoutedEventArgs e)
    {
        var file = OldHistory.DefaultPath;
        if (!File.Exists(file))
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Find ipmsg.db, the history of the original IP Messenger", Filter = "IP Messenger history|*.db" };
            if (dialog.ShowDialog(this) != true) return;
            file = dialog.FileName;
        }
        OldButton.IsEnabled = false;
        OldNote.Text = "Copying…";
        OldNote.Text = await bringIn(file);
        OldButton.IsEnabled = true;
    }

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Folder for received files", InitialDirectory = FolderBox.Text };
        if (dialog.ShowDialog(this) != true) return;
        FolderBox.Text = dialog.FolderName;
        Store();
    }

    void Sound_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Sound for new messages", Filter = "Sounds (*.wav)|*.wav",
            InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media")
        };
        if (dialog.ShowDialog(this) != true) return;
        SoundFileBox.Text = dialog.FileName;
        Store();
    }

    void Play_Click(object sender, RoutedEventArgs e)
    {
        if (!Desktop.Play(SoundFileBox.Text.Trim())) MessageWindow.Show(this, "This file cannot be played, so you hear the Windows sound. Choose a .wav file.", Title);
    }

    void HistoryFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = Path.GetDirectoryName(History.PathFor(settings.Port))!;
        try { Directory.CreateDirectory(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageWindow.Show(this, ex.Message, Title); return; }
        System.Diagnostics.Process.Start("explorer.exe", $"\"{folder}\"");
    }

    /// <summary>Update as soon as the window is open.</summary>
    public bool UpdateNow { get; init; }
    /// <summary>Start with the About page.</summary>
    public bool ShowAbout { get; init; }

    /// <summary>The new version is ready, so the app has to close.</summary>
    public bool Restart { get; private set; }
    readonly CancellationTokenSource closed = new();

    void ShowUpdate(string? note = null)
    {
        var r = Updates.Found;
        UpdateCard.Visibility = r is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateButton.Visibility = r is null ? Visibility.Visible : Visibility.Collapsed;
        UpdateTitle.Text = $"Version {r?.Version} is here";
        UpdateState.Text = "Updating closes the app and opens it again.";
        UpdateNews.ItemsSource = r?.News;
        UpdateProgress.Visibility = Visibility.Collapsed;
        UpdateNote.Text = note ?? $"Version {Updates.Current}";
        UpdateButton.IsEnabled = InstallButton.IsEnabled = true;
    }

    void ShowProgress(int percent)
    {
        if (InstallButton.IsEnabled) return; // it ended already
        UpdateState.Text = $"Downloading: {percent}%";
        UpdateProgress.Value = percent;
        UpdateProgress.Visibility = Visibility.Visible;
    }

    async void Update_Click(object sender, RoutedEventArgs e)
    {
        UpdateButton.IsEnabled = InstallButton.IsEnabled = false;
        try
        {
            if (Updates.Found is null)
            {
                UpdateNote.Text = "Looking…";
                var newest = await Updates.FindAsync() is null;
                if (newest || !UpdateNow) { ShowUpdate(newest ? $"You have version {Updates.Current}, the newest one." : null); return; }
            }
            var r = Updates.Found!;
            ShowUpdate(); // with what is new
            UpdateButton.IsEnabled = InstallButton.IsEnabled = false;
            ShowProgress(0);
            await Updates.DownloadAsync(r, new Progress<int>(ShowProgress), closed.Token);
            Restart = true;
            DialogResult = true;
            if (DialogResult != true) { Restart = false; ShowUpdate(); } // still open: something has to be corrected first
        }
        catch (OperationCanceledException) { } // the window was closed
        catch (IOException ex) { Updates.Found = null; ShowUpdate(ex.Message); } // look again the next time
    }

    /// <summary>Saves all that is right. Returns the first thing that is not, which stays as it was.</summary>
    (System.Windows.Controls.TabItem Tab, System.Windows.Controls.Control Box, string Why)? Store()
    {
        (System.Windows.Controls.TabItem, System.Windows.Controls.Control, string)? wrong = null;
        void Wrong(System.Windows.Controls.TabItem tab, System.Windows.Controls.Control box, string why) => wrong ??= (tab, box, why);

        if (IdleBox.IsChecked != true) settings.AwayAfterMinutes = 0;
        else if (int.TryParse(MinutesBox.Text, out var minutes) && minutes is >= 1 and <= 600) settings.AwayAfterMinutes = minutes;
        else Wrong(AwayTab, MinutesBox, "Enter a number of minutes from 1 to 600.");

        if (HotkeyBox.IsChecked != true) settings.Hotkey = "";
        else if (LetterBox.Text is [>= 'A' and <= 'Z']) settings.Hotkey = LetterBox.Text;
        else Wrong(GeneralTab, LetterBox, "Enter one letter from A to Z for the hotkey.");

        string[] extra = [.. ExtraBox.Text.Split('\n').Select(a => a.Trim()).Where(a => a != "")];
        if (extra.FirstOrDefault(a => !Settings.IsAddress(a)) is not { } bad) settings.ExtraAddresses = extra;
        else Wrong(NetworkTab, ExtraBox, $"\"{bad}\" is not an address. Use four numbers, for example 192.168.5.255.");

        settings.AutoSave = AutoSaveBox.IsChecked == true;
        if (settings.AutoSave)
        {
            if (int.TryParse(MegabytesBox.Text, out var megabytes) && megabytes is >= 1 and <= 10_000) settings.AutoSaveMB = megabytes;
            else Wrong(FilesTab, MegabytesBox, "Enter a size from 1 to 10000 MB.");
            try
            {
                var folder = FolderBox.Text.Trim();
                if (!Path.IsPathFullyQualified(folder)) throw new IOException(@"Enter the whole path, for example D:\Received.");
                Directory.CreateDirectory(folder);
                settings.SaveFolder = folder;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Wrong(FilesTab, FolderBox, $"This folder cannot be used.\n\n{ex.Message}");
            }
        }
        var theme = (string)ThemeBox.SelectedValue;
        if (theme != settings.Theme) Look.Use(settings.Theme = theme);
        settings.ByGroup = ByGroupBox.IsChecked == true;
        settings.ListOffline = OfflineBox.IsChecked == true;
        settings.ShowAddress = AddressBox.IsChecked == true;
        settings.HideText = HideTextBox.IsChecked == true;
        settings.SoundFile = SoundFileBox.Text;
        settings.Seal = SealBox.IsChecked == true;
        settings.TellOpened = OpenedBox.IsChecked == true;
        settings.AwayWhenLocked = LockBox.IsChecked == true;
        settings.Beside = BesideBox.IsChecked == true;
        settings.KeepHistory = KeepBox.IsChecked == true;
        settings.CheckUpdates = UpdatesBox.IsChecked == true;
        settings.Name = NameBox.Text;
        settings.Group = GroupBox.Text;
        settings.Picture = picture;
        settings.PopUp = PopUpBox.IsChecked == true;
        settings.Sound = SoundBox.IsChecked == true;
        settings.AwayMessages = AwayBox.Text.Split('\n');
        try
        {
            settings.Save();
            if (settings.StartWithWindows != (StartBox.IsChecked == true)) settings.StartWithWindows = StartBox.IsChecked == true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            MessageWindow.Show(this, $"The settings work now but could not be saved for next time.\n\n{ex.Message}", Title);
        }
        return wrong;
    }
}
