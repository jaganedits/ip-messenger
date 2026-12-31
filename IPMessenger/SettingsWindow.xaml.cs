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
        PortNote.Text = $"This app uses port {settings.Port}, or {settings.Port + 1} together with the original (UDP and TCP). A firewall between the offices must let it through.";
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
        VersionNote.Text = $"Version {Updates.Current}";
        ShowUpdate();
        ContentRendered += (_, _) => { if (UpdateNow) Update_Click(this, new()); }; // Loaded can come twice
        Closed += (_, _) => closed.Cancel();
    }

    void ShowPicture(byte[]? data)
    {
        PictureBrush.ImageSource = Pictures.Face(picture = data);
        NoPictureButton.IsEnabled = data is not null;
        NoPicture.Visibility = data is null ? Visibility.Visible : Visibility.Collapsed;
    }

    void Picture_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Your picture", Filter = "Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff" };
        if (dialog.ShowDialog(this) != true) return;
        try { ShowPicture(Pictures.MakeFace(dialog.FileName)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageWindow.Show(this, ex.Message, Title); }
    }

    void NoPicture_Click(object sender, RoutedEventArgs e) => ShowPicture(null);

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
        if (dialog.ShowDialog(this) == true) FolderBox.Text = dialog.FolderName;
    }

    void Sound_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Sound for new messages", Filter = "Sounds (*.wav)|*.wav",
            InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media")
        };
        if (dialog.ShowDialog(this) == true) SoundFileBox.Text = dialog.FileName;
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

    void Wrong(int tab, System.Windows.Controls.Control box, string why)
    {
        Tabs.SelectedIndex = tab;
        MessageWindow.Show(this, why, Title);
        Dispatcher.BeginInvoke(() => box.Focus()); // once the page is shown
    }

    /// <summary>Update as soon as the window is open.</summary>
    public bool UpdateNow { get; init; }

    /// <summary>The new version is ready, so the app has to close.</summary>
    public bool Restart { get; private set; }
    readonly CancellationTokenSource closed = new();

    void ShowUpdate(string? note = null)
    {
        UpdateButton.Content = Updates.Found is { } r ? $"_Update to {r.Version}" : "Check for _updates";
        UpdateNote.Text = note ?? (Updates.Found is null ? $"You have version {Updates.Current}."
            : $"You have version {Updates.Current}. Updating saves these settings, then closes the app and opens it again.");
        UpdateButton.IsEnabled = true;
    }

    async void Update_Click(object sender, RoutedEventArgs e)
    {
        UpdateButton.IsEnabled = false;
        try
        {
            if (Updates.Found is null)
            {
                UpdateNote.Text = "Looking…";
                var newest = await Updates.FindAsync() is null;
                if (newest || !UpdateNow) { ShowUpdate(newest ? $"You have version {Updates.Current}, the newest one." : null); return; }
            }
            var r = Updates.Found!;
            await Updates.DownloadAsync(r, new Progress<int>(p => { if (!UpdateButton.IsEnabled) UpdateNote.Text = $"Downloading version {r.Version}: {p}%"; }), closed.Token);
            if (!Store()) { ShowUpdate(); return; }
            Restart = true;
            DialogResult = true;
        }
        catch (OperationCanceledException) { } // the window was closed
        catch (IOException ex) { Updates.Found = null; ShowUpdate(ex.Message); } // look again the next time
    }

    void Save_Click(object sender, RoutedEventArgs e) { if (Store()) DialogResult = true; }

    /// <summary>False if something has to be corrected first.</summary>
    bool Store()
    {
        var minutes = 0;
        if (IdleBox.IsChecked == true && (!int.TryParse(MinutesBox.Text, out minutes) || minutes is < 1 or > 600))
        {
            Wrong(3, MinutesBox, "Enter a number of minutes from 1 to 600.");
            return false;
        }
        if (HotkeyBox.IsChecked == true && LetterBox.Text is not [>= 'A' and <= 'Z'])
        {
            Wrong(0, LetterBox, "Enter one letter from A to Z for the hotkey.");
            return false;
        }
        string[] extra = [.. ExtraBox.Text.Split('\n').Select(a => a.Trim()).Where(a => a != "")];
        if (extra.FirstOrDefault(a => !Settings.IsAddress(a)) is { } wrong)
        {
            Wrong(4, ExtraBox, $"\"{wrong}\" is not an address. Use four numbers, for example 192.168.5.255.");
            return false;
        }
        var megabytes = settings.AutoSaveMB;
        if (AutoSaveBox.IsChecked == true)
        {
            if (!int.TryParse(MegabytesBox.Text, out megabytes) || megabytes is < 1 or > 10_000)
            {
                Wrong(2, MegabytesBox, "Enter a size from 1 to 10000 MB.");
                return false;
            }
            try
            {
                if (!Path.IsPathFullyQualified(FolderBox.Text.Trim())) throw new IOException(@"Enter the whole path, for example D:\Received.");
                Directory.CreateDirectory(FolderBox.Text.Trim());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Wrong(2, FolderBox, $"This folder cannot be used.\n\n{ex.Message}");
                return false;
            }
            settings.SaveFolder = FolderBox.Text;
        }
        settings.AutoSave = AutoSaveBox.IsChecked == true;
        settings.AutoSaveMB = megabytes;
        settings.Theme = (string)ThemeBox.SelectedValue;
        settings.ByGroup = ByGroupBox.IsChecked == true;
        settings.ListOffline = OfflineBox.IsChecked == true;
        settings.ShowAddress = AddressBox.IsChecked == true;
        settings.Hotkey = HotkeyBox.IsChecked == true ? LetterBox.Text : "";
        settings.HideText = HideTextBox.IsChecked == true;
        settings.SoundFile = SoundFileBox.Text;
        settings.Seal = SealBox.IsChecked == true;
        settings.TellOpened = OpenedBox.IsChecked == true;
        settings.AwayWhenLocked = LockBox.IsChecked == true;
        settings.ExtraAddresses = extra;
        settings.CheckUpdates = UpdatesBox.IsChecked == true;
        settings.Beside = BesideBox.IsChecked == true;
        settings.KeepHistory = KeepBox.IsChecked == true;
        settings.Name = NameBox.Text;
        settings.Group = GroupBox.Text;
        settings.Picture = picture;
        settings.PopUp = PopUpBox.IsChecked == true;
        settings.Sound = SoundBox.IsChecked == true;
        settings.AwayAfterMinutes = minutes;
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
        return true;
    }
}
