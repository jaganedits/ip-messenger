using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace IPMessenger;

public partial class MainWindow : Window
{
    const int DaysShown = 7, LinesShown = 200; // a chat starts with these, older messages are in the History window

    readonly LanClient client;
    readonly History history;
    readonly Settings settings;
    readonly string pictures;
    readonly Dictionary<Conversation, PopUpWindow> popUps = [];
    readonly Conversation me = Conversation.ForSeveral(); // only for our own face
    readonly DispatcherTimer idleTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    readonly Forms.ToolStripMenuItem awayItem = new("Away");
    readonly Forms.NotifyIcon tray;
    readonly ObservableCollection<Conversation> people = [];
    readonly ListCollectionView peopleView;
    readonly DispatcherTimer retryTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromMinutes(1) }; // later every few hours
    string saveFolder;

    /// <summary>Scrolls the chat. It is part of a template, because only then the list can leave out what is not in sight.</summary>
    ScrollViewer Scroller { get { LinesList.ApplyTemplate(); return (ScrollViewer)LinesList.Template.FindName("Scroller", LinesList); } }

    // While there are unread messages, the icon near the clock blinks, as in the original.
    readonly DispatcherTimer blinkTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    readonly System.Drawing.Icon quietIcon, newIcon;
    bool fromTray; // it was hidden, and is on the taskbar only until the new messages are read
    Version? toldAbout;

    Conversation? notified;
    DateTime shownDay = DateTime.Today;
    bool restart, aboutUpdate, exiting, windowsClosing, toldAboutTray, historyFailed, awayByItself, locked;

    public MainWindow(LanClient client, History history, Settings settings)
    {
        InitializeComponent();
        this.client = client;
        this.history = history;
        this.settings = settings;
        pictures = Pictures.FolderFor(settings.Port);
        saveFolder = settings.SaveFolder;
        Conversation.OwnKey = $"{client.User}\n{client.Host}".ToUpperInvariant(); // as in Peer.Key
        LoadHistory();
        peopleView = new(people) { Filter = o => o is Conversation c && (// Those selected stay in sight, so nobody gets or misses a message unnoticed.
            PeopleList.SelectedItems.Contains(c) || (FindBox.Text.Trim() != "" ? c.Matches(FindBox.Text)
                : settings.ListOffline || c.Online || c.IsPinned || c.HasUnread || c.Opened || c.Lines.Any(l => l.IsWaiting))) };
        // People move by themselves when they write, come, go or change their group.
        foreach (var live in new[] { peopleView.LiveGroupingProperties, peopleView.LiveSortingProperties, peopleView.LiveFilteringProperties })
            foreach (var name in new[] { nameof(Conversation.IsNew), nameof(Conversation.IsPinned), nameof(Conversation.Section), nameof(Conversation.GroupKey), nameof(Conversation.Online), nameof(Conversation.Latest), nameof(Conversation.Name) }) live.Add(name);
        peopleView.LiveFilteringProperties.Add(nameof(Conversation.HasUnread));
        peopleView.LiveFilteringProperties.Add(nameof(Conversation.Opened));
        peopleView.LiveSortingProperties.Add(nameof(Conversation.GroupPlace));
        (peopleView.IsLiveGrouping, peopleView.IsLiveSorting, peopleView.IsLiveFiltering) = (true, true, true);
        ArrangePeople();
        PeopleList.ItemsSource = peopleView;
        // When people move by themselves, WPF sometimes puts a new heading in the wrong place. Sorting again puts it right.
        ((System.Collections.Specialized.INotifyCollectionChanged)peopleView).CollectionChanged += (_, e) =>
        {
            if (e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Reset) Dispatcher.BeginInvoke(DispatcherPriority.Background, KeepOrder);
        };
        PeopleList.PreviewMouseLeftButtonUp += (_, _) => Dispatcher.BeginInvoke(() => { Settle(); KeepOrder(); });
        SealBox.IsChecked = settings.Seal;
        client.Extra = [.. settings.ExtraAddresses.Select(System.Net.IPAddress.Parse)];
        ShowStatuses();

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open", null, (_, _) => BringBack());
        awayItem.Click += (_, _) => StatusBox.SelectedIndex = IsAway ? 0 : 1;
        menu.Items.Add(awayItem);
        menu.Items.Add("Settings", null, (_, _) => { BringBack(); OpenSettings(); });
        menu.Items.Add("Exit", null, (_, _) => Exit());
        quietIcon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)!;
        newIcon = WithSpot(quietIcon);
        blinkTimer.Tick += (_, _) => tray!.Icon = tray.Icon == newIcon ? quietIcon : newIcon;
        TaskbarItemInfo = new();
        tray = new()
        {
            Icon = quietIcon,
            Text = Title,
            ContextMenuStrip = menu,
            Visible = true
        };
        tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) BringBack(); };
        tray.BalloonTipClicked += (_, _) =>
        {
            BringBack();
            if (aboutUpdate) OpenSettings(update: true);
            if (notified is not null) Select(notified);
        };

        client.PeerOnline += p =>
        {
            var c = Find(p);
            // With both apps on one PC, this one is better: it knows more.
            if (!c.Online || c.Peer.Key == p.Key || !client.RunsThisApp(c.Peer)) SetPeer(c, p, online: true);
            foreach (var l in c.Lines.Where(l => l.OwesNotice).ToList()) TellOpened(c, l);
            SendWaiting(c);
        };
        client.MessageOpened += OnOpened;
        client.PictureReceived += (p, data) => Find(p).Picture = Pictures.Face(data);
        client.Picture = settings.Picture;
        client.PeerOffline += OnOffline;
        client.MessageReceived += OnMessage;
        client.AutoReplyReceived += OnAutoReply;
        client.MessageUnreadable += p => OnMessage(p, new(0, "A message arrived but could not be verified, so it is not shown. Ask them to send it again.", true, [], false, false));

        idleTimer.Tick += (_, _) => AwayWhenIdle();
        idleTimer.Start();
        // Someone who seems online but did not answer.
        retryTimer.Tick += (_, _) => { foreach (var c in people.Where(c => c.Online).ToList()) { SendWaiting(c); TellRead(c); } if (client.Beside) _ = client.RefreshAsync(); };
        retryTimer.Start();
        SystemEvents.SessionSwitch += (_, e) => Dispatcher.BeginInvoke(() =>
        {
            if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock) OnLock(e.Reason == SessionSwitchReason.SessionLock);
        });
        // The theme's own colours come first.
        Loaded += (_, _) => Look.Apply();
        SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, Look.Apply);
        Application.Current.SessionEnding += (_, _) => windowsClosing = true;
        Closing += (_, e) =>
        {
            if (windowsClosing) return;
            if (!exiting)
            {
                e.Cancel = true;
                Hide();
                if (!toldAboutTray) Notify(null, "IP Messenger is still running", "You will keep receiving messages. To close it, right-click this icon and choose Exit.");
                toldAboutTray = true;
                return;
            }
            if (client.WaitingFiles is > 0 and var n)
                e.Cancel = !MessageWindow.Ask(this, $"{n} attached file(s) have not been saved by the other person yet. If you close now, they can no longer get them.\n\nClose anyway?",
                    Title);
            if (restart && !e.Cancel) e.Cancel = !StartNew(); // it waits until this app has closed
            exiting = !e.Cancel;
        };
        Closed += (_, _) => { blinkTimer.Stop(); tray.Dispose(); client.Dispose(); Application.Current.Shutdown(); }; // pop-ups may still be open
        updateTimer.Tick += (_, _) => LookForUpdate();
        updateTimer.Start();
        Activated += (_, _) =>
        {
            fromTray = false;
            Seen();
            if (shownDay == DateTime.Today) return;
            shownDay = DateTime.Today; // the app can run for days, so "Today" may be over
            foreach (var c in people) c.Refresh();
        };
    }

    /// <summary>Closes the app, not only its window.</summary>
    public void Exit() { exiting = true; Close(); }

    /// <summary>Joins the network. The window may stay hidden in the tray.</summary>
    public async void Start()
    {
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook((nint _, int message, nint _, nint _, ref bool _) =>
        {
            if (message == Desktop.HotkeyMessage) BringBack();
            return 0;
        });
        SetHotkey();
        if (client.Beside && !settings.Beside)
            Notify(null, "The original IP Messenger is running too", "Both work. Colleagues on the original see you twice, once for each app.");
        try { await client.RunAsync(); }
        catch (Exception ex) { MessageWindow.Show(this, $"The network connection stopped: {ex.Message}", Title); }
    }

    /// <summary>The open chat. With several people selected, a stand-in that holds what is written to all of them.</summary>
    Conversation? Current => PeopleList.SelectedItems.Count > 1 ? several : PeopleList.SelectedItem as Conversation;
    Conversation several = Conversation.ForSeveral();
    bool choosing, listIsStale;

    List<Conversation> Chosen => [.. PeopleList.SelectedItems.Cast<Conversation>().Where(c => !client.IsMe(c.Peer))];

    void Seen()
    {
        if (Current is not { } c || !IsActive) return; // the user is not looking
        ReadAll(c);
        if (popUps.TryGetValue(c, out var w)) w.Close();
    }

    void ReadAll(Conversation c)
    {
        if (c.LastNo != 0) (c.OwesRead, c.LastNo) = (c.LastNo, 0);
        c.MarkRead();
        ShowUnread();
        Settle();
        TellRead(c);
    }

    /// <summary>Those read go back to their group, once their chat is closed. Not during a click: it would hit whoever moves under the mouse.</summary>
    void Settle()
    {
        if (Mouse.LeftButton == MouseButtonState.Pressed) return;
        foreach (var c in people.Where(c => c.IsNew && !c.HasUnread && !c.Opened)) c.IsNew = false;
    }

    /// <summary>One notice for all messages so far. Tried again later if they can't be reached.</summary>
    async void TellRead(Conversation c)
    {
        if (c.OwesRead == 0 || !c.Online || !client.RunsThisApp(c.Peer)) return;
        var no = c.OwesRead;
        c.OwesRead = 0; // not twice at the same time
        if (!await client.TellOpenedAsync(c.Peer, no) && c.OwesRead == 0) c.OwesRead = no;
    }

    // --- Status and settings

    bool IsAway => StatusBox.SelectedIndex > 0;

    void ShowStatuses()
    {
        var now = StatusBox.SelectedItem;
        StatusBox.ItemsSource = settings.AwayMessages.Prepend("Available").ToArray();
        StatusBox.SelectedItem = now;
        if (StatusBox.SelectedIndex < 0) StatusBox.SelectedIndex = 0;
    }

    void Status_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (StatusBox.SelectedIndex < 0) return; // the list is being replaced
        awayByItself = false; // chosen by hand, unless AwayWhenIdle says otherwise
        awayItem.Checked = IsAway;
        ShowMe();
    }

    /// <summary>Tells the others who we are, and shows our own face at the bottom left.</summary>
    void ShowMe()
    {
        client.SetProfile(settings.Name, settings.Group, IsAway ? (string)StatusBox.SelectedItem : null);
        me.Picture = Pictures.Face(settings.Picture);
        me.SetPeer(me.Peer with { Nick = settings.Name, Away = IsAway }, online: true);
        StatusBox.DataContext = me;
    }

    /// <summary>All chats, or people under their groups.</summary>
    void View_Checked(object sender, RoutedEventArgs e)
    {
        if (settings.ByGroup == (sender == GroupsView)) return; // set by ArrangePeople
        settings.ByGroup = sender == GroupsView;
        try { settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // it works now, only not after the next start
        ArrangePeople();
        if (Current is { } c) PeopleList.ScrollIntoView(c);
    }

    void OnLock(bool now)
    {
        locked = now; // after unlocking, AwayWhenIdle ends an Away that was not chosen by hand
        if (!now || !settings.AwayWhenLocked || IsAway) return;
        StatusBox.SelectedIndex = 1;
        awayByItself = true;
    }

    void SetHotkey()
    {
        if (!Desktop.SetHotkey(new WindowInteropHelper(this).Handle, settings.Hotkey))
            Notify(null, "Hotkey not available", $"Another program already uses Ctrl+Alt+{settings.Hotkey}. Choose another letter in Settings.");
    }

    /// <summary>Chats: new messages on top, then those pinned. Groups: our own first and people without one last, and in each group also new messages and those pinned first. Then those online, the newest chat, the name.</summary>
    void ArrangePeople()
    {
        Conversation.ShowAddress = settings.ShowAddress;
        Conversation.OwnGroup = settings.Group;
        Conversation.ByGroup = settings.ByGroup;
        (ChatsView.IsChecked, GroupsView.IsChecked) = (!settings.ByGroup, settings.ByGroup);
        ListTitle.Text = settings.ByGroup ? "Groups" : "Chats";
        using (peopleView.DeferRefresh())
        {
            peopleView.GroupDescriptions.Clear();
            peopleView.SortDescriptions.Clear();
            peopleView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Conversation.Section), null, StringComparison.CurrentCultureIgnoreCase));
            if (settings.ByGroup)
            {
                peopleView.SortDescriptions.Add(new(nameof(Conversation.GroupPlace), ListSortDirection.Ascending));
                peopleView.SortDescriptions.Add(new(nameof(Conversation.GroupKey), ListSortDirection.Ascending));
            }
            peopleView.SortDescriptions.Add(new(nameof(Conversation.IsNew), ListSortDirection.Descending));
            peopleView.SortDescriptions.Add(new(nameof(Conversation.IsPinned), ListSortDirection.Descending));
            peopleView.SortDescriptions.Add(new(nameof(Conversation.Online), ListSortDirection.Descending));
            peopleView.SortDescriptions.Add(new(nameof(Conversation.Latest), ListSortDirection.Descending));
            peopleView.SortDescriptions.Add(new(nameof(Conversation.Name), ListSortDirection.Ascending));
        }
    }

    void KeepOrder()
    {
        if (peopleView.IsLiveSorting != true || Mouse.LeftButton == MouseButtonState.Pressed) return;
        var places = peopleView.Cast<Conversation>().Select(c => settings.ByGroup ? c.GroupPlace : c.IsNew ? 0 : c.IsPinned ? 1 : 2).ToList();
        if (!places.SequenceEqual(places.Order())) peopleView.Refresh();
    }

    void Select(Conversation c)
    {
        c.Opened = true; // listed while the chat is open, even when offline people are not
        if (!peopleView.Contains(c))
        {
            FindBox.Clear();
            peopleView.Refresh();
        }
        PeopleList.SelectedItem = c;
    }

    void AwayWhenIdle()
    {
        if (locked) return;
        if (settings.AwayAfterMinutes > 0 && !IsAway && Desktop.Idle >= TimeSpan.FromMinutes(settings.AwayAfterMinutes))
        {
            StatusBox.SelectedIndex = 1;
            awayByItself = true;
        }
        else if (awayByItself && Desktop.Idle < TimeSpan.FromSeconds(10))
            StatusBox.SelectedIndex = 0;
    }

    void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    void Update_Click(object sender, RoutedEventArgs e) => OpenSettings(update: true);
    void UpdateNews_Click(object sender, RoutedEventArgs e) => OpenSettings(about: true);
    void UpdateLater_Click(object sender, RoutedEventArgs e) => UpdateBar.Visibility = Visibility.Collapsed; // the spot on the settings stays

    /// <param name="update">Install the new version at once. The settings show how far it is.</param>
    /// <param name="about">Show the page that tells what is new.</param>
    void OpenSettings(bool update = false, bool about = false)
    {
        if (OwnedWindows.Cast<Window>().FirstOrDefault(w => w is not HistoryWindow) is { } open) { open.Activate(); return; }
        // "accounts" and "Accounts" are one group: show it as most people write it.
        var groups = people.Where(c => c.HasGroup).GroupBy(c => c.GroupKey).OrderBy(g => g.Key)
            .Select(g => g.GroupBy(c => c.GroupName).MaxBy(n => n.Count())!.Key);
        var window = new SettingsWindow(settings, groups, BringInAsync) { Owner = this, UpdateNow = update, ShowAbout = update || about };
        var hotkey = settings.Hotkey;
        window.ShowDialog();
        client.Picture = settings.Picture;
        ShowStatuses();
        ArrangePeople();
        Current?.Refresh();
        if (settings.Hotkey != hotkey) SetHotkey(); // it says so when another program has it
        SealBox.IsChecked = settings.Seal;
        client.Extra = [.. settings.ExtraAddresses.Select(System.Net.IPAddress.Parse)];
        if (client.Extra.Length > 0) client.Announce();
        ShowMe();
        if (!window.Restart) return;
        if ((Input.Text.Trim() != "" || people.Append(several).Any(c => c.Attached.Count > 0))
            && !MessageWindow.Ask(this, "You wrote something that is not sent yet. It is lost if the app closes now.\n\nUpdate anyway?", Title)) return;
        restart = exiting = true;
        Close();
        restart = false; // still here: the user chose not to close
    }

    /// <summary>False if Windows does not let it start. Then this app stays open.</summary>
    bool StartNew()
    {
        try { Updates.StartDownloaded(settings.Port); return true; }
        catch (Win32Exception ex)
        {
            MessageWindow.Show(this, $"The new version could not be started, so this one stays open. An antivirus program may have stopped it.\n\n{ex.Message}", Title);
            return false;
        }
    }

    /// <summary>Every few hours. Says nothing if there is no internet, but tries again sooner.</summary>
    async void LookForUpdate()
    {
        updateTimer.Interval = TimeSpan.FromHours(3);
        if (!settings.CheckUpdates) return;
        try
        {
            if (await Updates.FindAsync() is not { } r) return;
            if (toldAbout == r.Version) return;
            toldAbout = r.Version;
            UpdateText.Text = $"Version {r.Version} is here";
            UpdateFrom.Text = $"You have {Updates.Current}";
            UpdateBar.Visibility = UpdateSpot.Visibility = Visibility.Visible;
            Notify(null, $"Version {r.Version} is available", "Click here to update.");
            aboutUpdate = true;
        }
        catch (IOException) { updateTimer.Interval = TimeSpan.FromMinutes(30); }
    }

    /// <summary>Once, after installing.</summary>
    public async void BringInOld() => Notify(null, "Old messages", await BringInAsync(OldHistory.DefaultPath));

    /// <summary>Adds the messages of the original IP Messenger. Returns what happened, to show.</summary>
    async Task<string> BringInAsync(string file)
    {
        List<HistoryEntry> added;
        try { added = await Task.Run(() => OldHistory.Import(file, history, pictures)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return $"The old messages could not be copied. {ex.Message}"; }
        if (added.Count == 0) return "There are no new messages to copy.";
        foreach (var g in added.Select(Own).GroupBy(KeyOf))
        {
            var last = g.Last();
            var c = Find(History.PeerOf(last));
            c.Merge(Recent(g).Select(Saved));
        }
        return $"{added.Count} messages with {added.Select(KeyOf).Distinct().Count()} people were added, from {added[0].Time:d MMM yyyy} to {added[^1].Time:d MMM yyyy}.";
    }

    /// <summary>Notes to ourselves from the original IP Messenger, where we had another key, belong to the same chat.</summary>
    HistoryEntry Own(HistoryEntry e) => e.Host.Equals(client.Host, StringComparison.OrdinalIgnoreCase)
        && Crypto.PlainName(e.User).Equals(Crypto.PlainName(client.User), StringComparison.OrdinalIgnoreCase)
            ? e with { User = client.User, Host = client.Host, Nick = settings.Name } : e;

    static string KeyOf(HistoryEntry e) => History.PeerOf(e).Key;

    void History_Click(object sender, RoutedEventArgs e) => ShowHistory(null);

    void PersonHistory_Click(object sender, RoutedEventArgs e) => ShowHistory(Current?.Peer.Key);

    void ShowHistory(string? only)
    {
        if (OwnedWindows.OfType<HistoryWindow>().FirstOrDefault() is { } open) open.Close(); // new messages may have arrived
        List<HistoryEntry> all;
        try { all = history.Load(Own); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageWindow.Show(this, $"The message history cannot be read.\n\n{ex.Message}", Title);
            return;
        }
        new HistoryWindow(all, only, Saved, (e, on) => Star(e.Time, History.PeerOf(e), e.Mine, on), found =>
        {
            BringBack();
            // Everyone in the history is in the list, unless they were removed when they went offline.
            Select(Find(History.PeerOf(found)));
        }) { Owner = this }.Show();
    }

    /// <summary>Also finds someone who changed from the original to this app, or runs both.</summary>
    Conversation Find(Peer p)
    {
        // While they are online, only from the same address: nobody else can slip into the chat.
        // What waits is not handed to a new key by itself. It stays in its own chat, to be cancelled or sent again.
        var c = people.FirstOrDefault(x => x.Peer.Key == p.Key) ?? people.FirstOrDefault(x => x.Peer.Person == p.Person
            && (p.EndPoint.Address.Equals(System.Net.IPAddress.None) || (x.Online ? x.Peer.EndPoint.Address.Equals(p.EndPoint.Address) : !x.Lines.Any(l => l.IsWaiting))));
        if (c is null) people.Add(c = new Conversation(p, online: false) { IsPinned = settings.Pinned.Contains(p.Person) });
        return c;
    }

    void OnOffline(Peer p)
    {
        var c = Find(p);
        if (c.Online && c.Peer.Key != p.Key) return; // the chat goes on with their other app
        if (client.OtherApp(p) is { } other) { SetPeer(c, other, online: true); return; }
        if (c.Lines.Count == 0 && !c.IsPinned && !PeopleList.SelectedItems.Contains(c)) people.Remove(c);
        else SetPeer(c, p, online: false);
    }

    void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { IsSeveral: false } c) return;
        c.IsPinned = !c.IsPinned;
        SavePin(c.Peer.Person, c.IsPinned ? c.Peer.Person : null);
        PeopleList.ScrollIntoView(c);
    }

    void SavePin(string before, string? now)
    {
        settings.Pinned = [.. settings.Pinned.Where(p => p != before && p != now), .. now is null ? Array.Empty<string>() : [now]];
        try { settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // it works now, only not after the next start
    }

    void SetPeer(Conversation c, Peer p, bool online)
    {
        if (c.IsPinned && c.Peer.Person != p.Person) SavePin(c.Peer.Person, p.Person); // they changed their name
        c.SetPeer(p, online);
        if (Current == several) { listIsStale = true; several.Choose(Chosen); }
        ListTitle.ToolTip = $"{people.Count(x => x.Online)} online";
    }

    /// <summary>Shows the window again, from the tray or behind other windows.</summary>
    public void BringBack()
    {
        fromTray = false;
        ShowActivated = true; // see Signal. Without it, a maximized window cannot be shown.
        Show();
        if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
        Activate();
    }

    static System.Drawing.Icon WithSpot(System.Drawing.Icon icon)
    {
        using var picture = icon.ToBitmap();
        using (var g = System.Drawing.Graphics.FromImage(picture))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var size = picture.Width * 0.6f;
            using var red = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(0xE8, 0x11, 0x23));
            g.FillEllipse(red, picture.Width - size, picture.Height - size, size, size);
        }
        return System.Drawing.Icon.FromHandle(picture.GetHicon()); // made once, and kept as long as the app runs
    }

    /// <summary>The number of unread messages, on the taskbar button and near the clock.</summary>
    void ShowUnread()
    {
        var n = people.Sum(c => c.Unread);
        TaskbarItemInfo.Overlay = n == 0 ? null : Look.Badge(n);
        tray.Text = n == 0 ? Title : $"{Title}: {n} new";
        if (blinkTimer.IsEnabled == n > 0) return;
        blinkTimer.IsEnabled = n > 0;
        tray.Icon = n > 0 ? newIcon : quietIcon;
        if (n > 0 || !fromTray || WindowState != WindowState.Minimized) return;
        fromTray = false;
        Hide(); // read in the pop-up: back to where it was
    }

    /// <summary>Makes the taskbar button blink. It is brought back first if the window is closed.</summary>
    void Signal()
    {
        if (!IsVisible)
        {
            // Notifications vanish after a few seconds. The taskbar button stays until the message is seen.
            fromTray = true;
            ShowActivated = false;
            WindowState = WindowState.Minimized;
            Show();
        }
        Desktop.Flash(new WindowInteropHelper(this).Handle);
    }

    void Notify(Conversation? about, string title, string text)
    {
        (notified, aboutUpdate) = (about, false);
        if (IsVisible && !IsActive) Desktop.Flash(new WindowInteropHelper(this).Handle);
        tray.ShowBalloonTip(5000, Short(title, 60), Short(text, 200), Forms.ToolTipIcon.None); // Windows allows 63 and 255
        static string Short(string s, int max) => s.Length <= max ? s : s[..max] + "…";
    }

    void LoadHistory()
    {
        try
        {
            // Two apps of one person are one chat. What still waits is only for whom it was written to.
            foreach (var g in history.Load(Own).GroupBy(KeyOf)
                .GroupBy(k => k.Any(e => e.Mine && e.Status == ChatLine.Waiting) ? k.Key : History.PeerOf(k.Last()).Person, (_, keys) => keys.SelectMany(k => k).OrderBy(e => e.Time).ToList()))
            {
                var last = g.Last();
                var peer = History.PeerOf(last);
                var c = new Conversation(peer, online: false) { IsPinned = settings.Pinned.Contains(peer.Person) };
                foreach (var e in Recent(g))
                {
                    c.Add(e.Mine && e.Status == ChatLine.Waiting ? StillWaiting(c, e) : Saved(e));
                }
                people.Add(c);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { HistoryProblem(ex); }
    }

    /// <summary>The messages a chat starts with. Those that still wait to be sent or opened are there however old they are.</summary>
    static IEnumerable<HistoryEntry> Recent(IEnumerable<HistoryEntry> all)
    {
        var list = all.ToList();
        return list.Where((e, i) => i >= list.Count - LinesShown && e.Time >= DateTime.Today.AddDays(-DaysShown)
            || (e.Mine ? e.Status == ChatLine.Waiting : e.Sealed && e.Opened == ""));
    }

    ChatLine Saved(HistoryEntry e)
    {
        var kept = (e.Pictures ?? []).Select(p => Path.Combine(pictures, Path.GetFileName(p))).ToLookup(File.Exists);
        var gone = e.Files.Select(f => $"Attached: {f}").Concat(kept[false].Select(_ => "Attached: a picture that is no longer there"));
        return new ChatLine(e.Mine, string.Join("\n", gone.Prepend(e.Text).Where(s => s != "")), [.. kept[true].Select(FileItem.Kept)])
        { Time = e.Time, Status = e.Status, No = e.No, Sealed = e.Sealed, Opened = e.Opened, Stored = true, With = History.PeerOf(e), ToSeveral = e.ToSeveral, Partly = gone.Any(), Starred = e.Starred };
    }

    /// <summary>A message that could not be sent before this app was closed.</summary>
    ChatLine StillWaiting(Conversation c, HistoryEntry e)
    {
        try
        {
            FileItem[] files = [.. (e.Pictures ?? []).Select(p => FileItem.Offer(c.NextFileId++, Path.Combine(pictures, Path.GetFileName(p)), picture: true)),
                .. (e.ToSend ?? []).Select(p => FileItem.Offer(c.NextFileId++, p))];
            return new(true, e.Text, files) { Time = e.Time, Status = e.Status, No = e.No, Sealed = e.Sealed, ToSeveral = e.ToSeveral, Stored = true, With = History.PeerOf(e), Starred = e.Starred };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(true, e.Shown, []) { Time = e.Time, Status = "Not sent: an attached file is no longer there", Partly = true };
        }
    }

    void Save(Conversation c, ChatLine line, bool mine)
    {
        // What is in the file already must stay right, or a sent message would be sent again.
        if (!settings.KeepHistory && !line.Stored) return;
        line.Stored = true;
        line.With ??= c.Peer; // a line that is saved again must be found under the same key
        var kept = line.Files.ToLookup(f => f.Picture && (!f.Incoming || f.State == FileState.Done));
        try { history.Add(new(line.Time, line.With.User, line.With.Host, c.Peer.Nick, mine, line.Text, [.. kept[false].Select(f => f.Label)], line.Status,
            mine || line.Sealed || line.Files.Any(f => f.Picture) ? line.No : 0, line.Sealed, line.Opened,
            kept[true].Any() ? [.. kept[true].Select(f => Path.GetFileName(f.Path))] : null,
            line.IsWaiting && kept[false].Any() ? [.. kept[false].Select(f => f.Path)] : null, line.ToSeveral, c.Peer.Group)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { HistoryProblem(ex); }
    }

    void HistoryProblem(Exception ex)
    {
        if (historyFailed) return;
        historyFailed = true; // say it once, not for every message
        Dispatcher.BeginInvoke(() => MessageWindow.Show(this, $"Message history is not working, so messages may not be saved.\n\n{ex.Message}", Title));
    }

    void OnMessage(Peer from, Message m)
    {
        var c = Find(from);
        if (c.Peer.Key != from.Key && client.Online(from) is { } now) SetPeer(c, now, online: true); // answer where they write
        var line = new ChatLine(false, m.Text, m.Files)
        {
            With = from,
            No = m.No, Sealed = m.Sealed,
            Status = string.Join(" · ", new[] { m.ToSeveral ? "Sent to several people" : "", m.Encrypted ? "" : "Not encrypted" }.Where(s => s != ""))
        };
        c.Add(line);
        Save(c, line, mine: false);
        FetchPictures(c, line);
        SaveFiles(c, line);
        if (!m.Sealed) c.LastNo = m.No;
        if (c != Current || !IsActive) { c.AddUnread(); ShowUnread(); }
        else ReadAll(c);
        if (c == Current) Scroller.ScrollToEnd();
        if (IsActive && c == Current) return;
        if (!IsActive) Signal();
        if (!IsActive && settings.PopUp && !settings.HideText && !IsAway && !Desktop.Presenting) PopUp(c, line);
        else NotifyQuietly(c, line);
    }

    // --- Pictures

    /// <summary>Pictures in the text come without asking, like in the original. Ten at most, as there.</summary>
    async void FetchPictures(Conversation c, ChatLine line)
    {
        FileItem[] wanted = [.. line.Files.Where(f => f.FitsInText).Take(10)];
        foreach (var f in wanted) await FetchPictureAsync(c, line, f);
    }

    /// <summary>The app that offered the file. The person may have another one by now.</summary>
    Peer Sender(Conversation c, FileItem f) => c.Lines.FirstOrDefault(l => l.Files.Contains(f))?.With is { } p && client.Online(p) is { } now ? now : c.Peer;

    async Task FetchPictureAsync(Conversation c, ChatLine line, FileItem f)
    {
        try { Directory.CreateDirectory(pictures); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { f.Fail($"Not saved. {ex.Message}"); return; }
        var atEnd = Scroller.VerticalOffset >= Scroller.ScrollableHeight - 1;
        await client.DownloadAsync(Sender(c, f), f, pictures);
        if (f.State != FileState.Done) return;
        Save(c, line, mine: false);
        if (c == Current && atEnd) _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, Scroller.ScrollToEnd);
    }

    void AddPicture(Conversation c, BitmapSource picture)
    {
        try { c.Attached.Add(FileItem.Offer(c.NextFileId++, Pictures.Save(pictures, picture), picture: true)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageWindow.Show(this, $"Could not add the picture.\n\n{ex.Message}", Title);
        }
    }

    /// <summary>Adds the copied picture. False if none was copied.</summary>
    bool PastePicture(Conversation c)
    {
        try
        {
            if (Clipboard.ContainsText() || Clipboard.GetDataObject() is not { } data || Pictures.From(data) is not { } picture) return false;
            AddPicture(c, picture);
            return true;
        }
        catch (System.Runtime.InteropServices.ExternalException) { return false; } // another program is using the clipboard
    }

    /// <summary>Lets Windows' own snipping tool take the picture, then picks it up from the clipboard.</summary>
    async void Capture_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } c) return;
        var copies = Desktop.CopyCount();
        WindowState = WindowState.Minimized; // out of the way
        await Task.Delay(400);
        var before = Desktop.Foreground();
        try { Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true }); }
        catch (Win32Exception ex)
        {
            BringBack();
            MessageWindow.Show(this, $"The Windows snipping tool did not start.\n\n{ex.Message}", Title);
            return;
        }
        nint tool = 0;
        for (var quiet = 0; Desktop.CopyCount() == copies && quiet < 40; quiet++) // 10 seconds to start, 2 after it closes
        {
            await Task.Delay(250);
            if (WindowState != WindowState.Minimized) return; // they came back by themselves
            var now = Desktop.Foreground();
            if (tool == 0 && now != before && now != 0) tool = now;
            if (tool != 0) quiet = now == tool ? 31 : Math.Max(quiet, 32);
        }
        BringBack();
        if (Desktop.CopyCount() == copies) return; // cancelled
        if (c != Current && c != several) Select(c);
        var had = c.Attached.Count;
        if (!PastePicture(c)) MessageWindow.Show(this, "The picture could not be picked up. Try pasting it with Ctrl+V.", Title);
        else if (c.Attached.Count > had) Mark(c, c.Attached[^1], captured: true);
        Input.Focus();
    }

    void Picture_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is FileItem f) OpenPicture(this, f);
    }

    public static void OpenPicture(Window owner, FileItem f)
    {
        try { Process.Start(new ProcessStartInfo(f.Path) { UseShellExecute = true }); } // always a .png, named by us
        catch (Win32Exception ex) { MessageWindow.Show(owner, $"The picture could not be opened.\n\n{ex.Message}", owner.Title); }
    }

    // --- Sealed messages

    void Unseal_Click(object sender, RoutedEventArgs e)
    {
        if (Current is { } c && (sender as FrameworkElement)?.DataContext is ChatLine line) Unseal(c, line);
    }

    void Unseal(Conversation c, ChatLine line)
    {
        if (!line.Hidden) return;
        line.MarkOpened();
        Save(c, line, mine: false);
        c.Refresh();
        TellOpened(c, line);
        SaveFiles(c, line);
    }

    /// <summary>If they can't be reached now, they are told when they are next seen online.</summary>
    // ponytail: forgotten if this app closes first, save it with the history if that matters.
    async void TellOpened(Conversation c, ChatLine line)
    {
        line.OwesNotice = false; // not twice at the same time
        line.OwesNotice = client.Online(line.With ?? c.Peer) is not { } sender || !await client.TellOpenedAsync(sender, line.No);
    }

    void OnOpened(Peer by, uint no)
    {
        var c = people.FirstOrDefault(x => (x.Peer.Key == by.Key || x.Peer.Person == by.Person) && x.Lines.Any(l => l.Mine && l.No == no));
        if (c?.Lines.FirstOrDefault(l => l.Mine && l.No == no) is not { } last) return;
        // Those before an ordinary message were read with it. A sealed one is opened by itself.
        foreach (var line in c.Lines.Where(l => l.Mine && l.Opened == "" && (l == last
            || !last.Sealed && !l.Sealed && l.No != 0 && l.No < no && l.Status.StartsWith("Delivered"))).ToList())
        {
            line.MarkOpened();
            if (line.Status != "Sending…") Save(c, line, mine: true); // otherwise saved when sending ends
        }
        // Not for every one of many people who got the same message.
        if (settings.TellOpened && !IsAway && !(IsActive && c == Current) && (last.Sealed || !last.ToSeveral))
            Notify(c, $"{c.Name} opened your message", settings.HideText || last.Sealed || last.Summary == "" ? "Click here to open the chat." : last.Summary);
    }

    void OnAutoReply(Peer from, string text, bool encrypted)
    {
        var c = Find(from);
        var line = new ChatLine(false, text, []) { Status = encrypted ? "Automatic reply" : "Automatic reply, not encrypted" };
        c.Add(line);
        Save(c, line, mine: false);
        if (c == Current) Scroller.ScrollToEnd();
        if (c != Current || !IsActive) { c.AddUnread(); ShowUnread(); }
    }

    void PopUp(Conversation c, ChatLine line)
    {
        if (!popUps.TryGetValue(c, out var w))
        {
            popUps[c] = w = new PopUpWindow(c, async text => Problem(c, text, []) ?? await DeliverAsync(c, text, []),
                () => { BringBack(); Select(c); }, l => Unseal(c, l), popUps.Count);
            w.Closed += (_, _) => { popUps.Remove(c); ReadAll(c); };
            w.Add(line);
            w.Show();
        }
        else w.Add(line);
        if (settings.Sound) Desktop.Play(settings.SoundFile);
    }

    void Line_MouseEnter(object sender, MouseEventArgs e) => ((sender as FrameworkElement)?.DataContext as ChatLine)?.LetSelect();
    void Line_FocusChanged(object sender, DependencyPropertyChangedEventArgs e) => ((sender as FrameworkElement)?.DataContext as ChatLine)?.LetSelect();

    void NotifyQuietly(Conversation c, ChatLine line) => Notify(c, $"New message from {c.Name}", settings.HideText ? "Click here to read it." : line.Summary);

    void People_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (choosing) return;
        // Moving to another place in the list must not close the chat.
        if (Current is null && e.RemovedItems is [Conversation moved] && people.Contains(moved))
        {
            Dispatcher.BeginInvoke(() => { if (Current is null) Select(moved); });
            return;
        }
        ShowChosen();
    }

    void ShowChosen()
    {
        var before = ChatPane.DataContext as Conversation;
        var many = PeopleList.SelectedItems.Count > 1;
        if (many)
        {
            if (before != several) several = Conversation.ForSeveral();
            several.Choose(Chosen);
        }
        // The list keeps still meanwhile: people who move in it would drop out of the selection.
        (peopleView.IsLiveGrouping, peopleView.IsLiveSorting, peopleView.IsLiveFiltering) = (!many, !many, !many);
        if (!many && listIsStale)
        {
            listIsStale = false;
            Dispatcher.BeginInvoke(peopleView.Refresh);
        }
        // Like the text in the box, attachments come along when the receiver changes.
        if (before is not null && Current is { } now && now != before)
        {
            var files = before.Attached.ToList();
            before.Attached.Clear();
            foreach (var f in files) Attach(f.Path, f.Picture);
        }

        if (before is not null && before != Current) before.Opened = false;
        if (Current is { } chosen) chosen.Opened = true;
        ChatPane.DataContext = Current;
        ChatPane.Visibility = Current is null ? Visibility.Collapsed : Visibility.Visible;
        EmptyHint.Visibility = Current is null ? Visibility.Visible : Visibility.Collapsed;
        Seen();
        Settle();
        Scroller.ScrollToEnd();
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, Scroller.ScrollToEnd); // again once every message has its full height
    }

    // --- Finding people and choosing several

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F || Keyboard.Modifiers != ModifierKeys.Control) return;
        e.Handled = true;
        FindBox.Focus();
        FindBox.SelectAll();
    }

    IEnumerable<Conversation> Found => peopleView.Cast<Conversation>().Where(c => c.Matches(FindBox.Text));

    void Find_TextChanged(object sender, TextChangedEventArgs e)
    {
        FindHint.Visibility = FindBox.Text == "" ? Visibility.Visible : Visibility.Collapsed;
        peopleView.Refresh();
        NobodyFound.Visibility = FindBox.Text.Trim() != "" && !Found.Any() ? Visibility.Visible : Visibility.Collapsed;
    }

    void Find_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) FindBox.Clear();
        else if (e.Key == Key.Enter && FindBox.Text.Trim() != "" && Found.FirstOrDefault() is { } first)
        {
            Select(first);
            FindBox.Clear();
            Input.Focus();
        }
        else return;
        e.Handled = true;
    }

    /// <summary>Selects everyone in the group whose heading was clicked.</summary>
    void Group_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not CollectionViewGroup group) return;
        Choose([.. group.Items.OfType<Conversation>().Where(c => !client.IsMe(c.Peer))]);
        Input.Focus();
    }

    void LeaveSeveral_Click(object sender, RoutedEventArgs e) => Choose(Chosen.Take(1).ToList());

    void Choose(List<Conversation> all)
    {
        if (all.Count == 0) return;
        choosing = true; // one change, not one for each person
        try
        {
            PeopleList.UnselectAll();
            foreach (var c in all) PeopleList.SelectedItems.Add(c);
        }
        finally { choosing = false; }
        ShowChosen();
    }

    void Refresh_Click(object sender, RoutedEventArgs e) => _ = client.RefreshAsync();

    void Send_Click(object sender, RoutedEventArgs e) => _ = SendAsync();

    void Input_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && Current is { } c && PastePicture(c)) e.Handled = true;
        if (e.Key == Key.Escape && Current is { HasReply: true } answered) { answered.ReplyTo = null; e.Handled = true; }
        if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        e.Handled = true;
        _ = SendAsync();
    }

    async Task SendAsync()
    {
        var text = Input.Text.Trim();
        if (Current is not { } c || text.Length == 0 && c.Attached.Count == 0) return;
        FileItem[] files = [.. c.Attached];
        if (c.IsSeveral)
        {
            var to = Chosen;
            if (to.Select(x => Problem(x, text, files)).FirstOrDefault(p => p is not null) is { } why)
                MessageWindow.Show(this, $"{why}\n\nNothing was sent. Hold Ctrl and click a person to leave them out.", Title);
            else if (to.Count > 0) await SendToAsync(c, to, text, files, SealBox.IsChecked == true);
            return;
        }
        if (c.ReplyTo is { } line) text = ChatLine.Reply(line.Mine ? settings.Name : c.Name, line, text, SealBox.IsChecked == true);
        if (Problem(c, text, files) is { } problem)
        {
            MessageWindow.Show(this, problem, Title);
            return;
        }
        Input.Clear();
        c.Attached.Clear();
        c.ReplyTo = null;
        await DeliverAsync(c, text, files, SealBox.IsChecked == true);
    }

    /// <summary>The message of a button next to it, or of its menu. In a menu of a picture, the data is the picture.</summary>
    static ChatLine? LineOf(object? sender)
    {
        var at = (sender as MenuItem)?.Parent is ContextMenu menu ? menu.PlacementTarget : sender as DependencyObject;
        while (at is not (null or FrameworkElement { DataContext: ChatLine })) at = System.Windows.Media.VisualTreeHelper.GetParent(at);
        return (at as FrameworkElement)?.DataContext as ChatLine;
    }

    /// <summary>The picture that was clicked, or the only one of the message.</summary>
    static FileItem? PictureOf(object sender) =>
        (sender as MenuItem)?.Parent is ContextMenu { PlacementTarget: FrameworkElement { DataContext: FileItem f } } ? f
        : LineOf(sender)?.ShownFiles is [{ Image: not null } one] ? one : null;

    void Menu_Click(object sender, RoutedEventArgs e)
    {
        // Not the button: it goes away when the mouse moves to the menu.
        var at = (DependencyObject)sender;
        while (at is not OnDemand) at = System.Windows.Media.VisualTreeHelper.GetParent(at);
        var menu = (ContextMenu)FindResource("MessageMenu");
        (menu.PlacementTarget, menu.Placement) = ((OnDemand)at, System.Windows.Controls.Primitives.PlacementMode.Bottom);
        menu.IsOpen = true;
    }

    /// <summary>A right-click opens it at the mouse again.</summary>
    void MessageMenu_Closed(object sender, RoutedEventArgs e) => ((ContextMenu)sender).ClearValue(ContextMenu.PlacementProperty);

    void MessageMenu_Opened(object sender, RoutedEventArgs e)
    {
        var menu = (ContextMenu)sender;
        if (LineOf(menu.Items[0]) is not { } line) return;
        bool[] fits = [Current is { IsSeveral: false }, line.HasText, PictureOf(menu.Items[0]) is not null, line.CanForward, line.Stored];
        for (var i = 0; i < fits.Length; i++) ((MenuItem)menu.Items[i]).Visibility = fits[i] ? Visibility.Visible : Visibility.Collapsed;
        ((MenuItem)menu.Items[^1]).Header = line.Starred ? "Remove _star" : "_Star";
    }

    /// <summary>Only the marked part, if there is one.</summary>
    void CopyText_Click(object sender, RoutedEventArgs e)
    {
        if (LineOf(sender) is not { HasText: true } line) return;
        var marked = ((sender as MenuItem)?.Parent as ContextMenu)?.PlacementTarget is TextBox { SelectionLength: > 0 } box ? box.SelectedText : line.Body;
        try { Clipboard.SetText(marked); }
        catch (System.Runtime.InteropServices.ExternalException) { MessageWindow.Show(this, "Another program is using the clipboard. Try again.", Title); }
    }

    void CopyPicture_Click(object sender, RoutedEventArgs e) { if (PictureOf(sender) is { } f) App.CopyPicture(f); }

    void Reply_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { IsSeveral: false } c || LineOf(sender) is not { } line) return;
        c.ReplyTo = line;
        Input.Focus();
    }

    void Star_Click(object sender, RoutedEventArgs e)
    {
        if (LineOf(sender) is { Stored: true, With: { } with } line) Star(line.Time, with, line.Mine, !line.Starred);
    }

    /// <summary>Gives a saved message a star or takes it away, here and in the file. False if that failed.</summary>
    bool Star(DateTime time, Peer with, bool mine, bool on)
    {
        try { history.Star(time, with.User, with.Host, mine, on); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageWindow.Show(this, $"The star could not be saved.\n\n{ex.Message}", Title);
            return false;
        }
        foreach (var l in people.SelectMany(c => c.Lines).Where(l => l.Stored && l.Time == time && l.Mine == mine && l.With?.Key == with.Key)) l.Starred = on;
        return true;
    }

    void Emoji_Click(object sender, RoutedEventArgs e)
    {
        Input.Focus();
        Emoji.OpenPanel();
    }

    void CancelReply_Click(object sender, RoutedEventArgs e)
    {
        if (Current is { } c) c.ReplyTo = null;
        Input.Focus();
    }

    async void Several_Click(object sender, RoutedEventArgs e)
    {
        var text = Input.Text.Trim();
        if (Current is not { } c) return;
        FileItem[] files = [.. c.Attached];
        if (text == "" && files.Length == 0)
        {
            MessageWindow.Show(this, "Write the message first, then choose who gets it.", Title);
            return;
        }
        var able = people.Where(x => !client.IsMe(x.Peer) && Problem(x, text, files) is null).ToList();
        if (able.Count == 0)
        {
            MessageWindow.Show(this, Problem(c, text, files) ?? "There is nobody else to send it to.", Title);
            return;
        }
        var pick = new PickPeopleWindow(able, c.IsSeveral ? Chosen : [c], files.Length > 0) { Owner = this };
        if (pick.ShowDialog() == true) await SendToAsync(c, pick.Chosen, text, files, SealBox.IsChecked == true);
    }

    async void Forward_Click(object sender, RoutedEventArgs e)
    {
        if (LineOf(sender) is not { Hidden: false } line) return;
        if (line.Files.Any(f => f.Path == ""))
        {
            MessageWindow.Show(this, "Save the attached files first, then forward the message.", Title);
            return;
        }
        FileItem[] files = [.. line.Files];
        var able = people.Where(x => !client.IsMe(x.Peer) && Problem(x, line.Body, files) is null).ToList();
        if (able.Count == 0)
        {
            MessageWindow.Show(this, "There is nobody to forward it to.", Title);
            return;
        }
        var pick = new PickPeopleWindow(able, [], files.Length > 0) { Owner = this, Title = "Forward to" };
        if (pick.ShowDialog() != true || !await SendToAsync(null, pick.Chosen, line.Body, files, SealBox.IsChecked == true || line.Sealed)) return;
        if (sender is Button button) await App.ShowTick(button);
    }

    /// <summary>Sends to everyone chosen, each in their own chat. False if someone cannot get it.</summary>
    /// <param name="writtenIn">Its text box and attachments are cleared. Null when forwarding.</param>
    async Task<bool> SendToAsync(Conversation? writtenIn, List<Conversation> chosen, string text, FileItem[] files, bool seal)
    {
        List<(Conversation To, FileItem[] Files)> parcels;
        try { parcels = [.. chosen.Select(x => (x, files.Select(f => FileItem.Offer(x.NextFileId++, f.Path, f.Picture)).ToArray()))]; } // progress is per person
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageWindow.Show(this, $"An attached file can no longer be read, so nothing was sent.\n\n{ex.Message}", Title);
            return false;
        }
        if (writtenIn is not null)
        {
            Input.Clear();
            writtenIn.Attached.Clear();
        }
        var note = new ChatLine(true, string.Join("\n", files.Select(f => $"Attached: {f.Label}").Prepend(text).Where(s => s != "")), []) { Status = "Sending…" };
        if (writtenIn is { IsSeveral: true })
        {
            writtenIn.Add(note);
            Scroller.ScrollToEnd();
        }
        var results = await Task.WhenAll(parcels.Select(x => DeliverAsync(x.To, text, x.Files, seal, toSeveral: chosen.Count > 1)));
        var missed = chosen.Where((_, i) => results[i] is not null).Select(x => x.Name).ToList();
        var waiting = chosen.Where(x => !missed.Contains(x.Name) && x.Lines.Any(l => l.IsWaiting)).Select(x => x.Name).ToList();
        note.Status = $"Sent to {chosen.Count - missed.Count - waiting.Count}" + (waiting.Count > 0 ? $" · {string.Join(", ", waiting)} later, when online" : "");
        if (missed.Count > 0)
            MessageWindow.Show(this, $"Not sent to: {string.Join(", ", missed)}\n\nThe reason is in their chats.", Title);
        return missed.Count == 0;
    }

    /// <summary>Why this can't be sent, or null.</summary>
    static string? Problem(Conversation c, string text, FileItem[] files) =>
        files.Length > 0 && c.Online && !c.Peer.TakesFiles ? $"{c.Name}'s app cannot receive files from this app."
        : LanClient.ByteCount(text) + LanClient.ByteCount(FileItem.ToOffer(files)) > LanClient.MaxMessageBytes
            ? "This message is too long or has too many attachments. Split it into smaller parts, or attach a folder instead of many files."
        : null;

    /// <summary>Sends now, or keeps the message until they are online. Returns why it can never be sent, or null.</summary>
    async Task<string?> DeliverAsync(Conversation c, string text, FileItem[] files, bool seal = false, bool toSeveral = false)
    {
        var behind = c.Lines.Any(l => l.IsWaiting); // keeps the order
        if (c.IsMe) files = [.. files.Select(f => f.ForMyself())];
        var line = new ChatLine(true, text, files) { Status = "Sending…", No = client.NextNo(), Sealed = seal, ToSeveral = toSeveral };
        c.Add(line);
        if (c == Current) Scroller.ScrollToEnd();
        if ((c.Online || c.IsMe) && !behind) await TrySendAsync(c, line);
        else
        {
            line.Status = ChatLine.Waiting;
            Save(c, line, mine: true);
            if (c.Online) SendWaiting(c);
        }
        return line.Status.StartsWith("Not ") ? line.Status : null;
    }

    async Task TrySendAsync(Conversation c, ChatLine line)
    {
        if (c.IsMe) // a note to ourselves stays here, or it would come back as a second message
        {
            line.Status = "Delivered";
            line.MarkOpened();
            Save(c, line, mine: true);
            return;
        }
        var before = line.Status;
        line.Status = "Sending…";
        // The same number every time, so a message whose confirmation got lost is not shown twice.
        var result = await client.SendAsync(c.Peer, line.Text, line.Files, line.Sealed, line.ToSeveral, line.No);
        line.Status = result switch
        {
            SendResult.Delivered => c.Peer.Encrypts ? "Delivered" : "Delivered, not encrypted",
            SendResult.NoFiles => "Not sent: their app cannot receive files from this app",
            SendResult.TooLong => "Not sent: too long",
            _ => ChatLine.Waiting
        };
        if (line.Status.StartsWith("Not "))
            foreach (var f in line.Files) f.Fail("Not offered, because the message was not sent");
        if (line.Status != before) Save(c, line, mine: true);
    }

    async void SendWaiting(Conversation c)
    {
        if (c.SendingWaiting) return;
        c.SendingWaiting = true;
        try
        {
            while (c.Online && c.Lines.FirstOrDefault(l => l.IsWaiting) is { } line)
            {
                await TrySendAsync(c, line);
                if (line.IsWaiting) break; // still no answer
            }
        }
        finally { c.SendingWaiting = false; }
    }

    void CancelWaiting_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } c || (sender as FrameworkElement)?.DataContext is not ChatLine { IsWaiting: true } line) return;
        line.Status = "Not sent: cancelled";
        foreach (var f in line.Files) f.Fail("");
        Save(c, line, mine: true);
    }

    void SendAgain_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } c || (sender as FrameworkElement)?.DataContext is not ChatLine { CanSendAgain: true } line) return;
        if ((line.Files.Any(f => !File.Exists(f.Path) && !Directory.Exists(f.Path)) ? "An attached file is no longer there." : Problem(c, line.Text, [.. line.Files])) is { } problem)
        {
            MessageWindow.Show(this, problem, Title);
            return;
        }
        foreach (var f in line.Files) f.OfferAgain();
        line.Status = ChatLine.Waiting;
        Save(c, line, mine: true);
        SendWaiting(c);
    }

    /// <summary>Saves received files without asking, if the user chose that. Folders have no known size, so they still ask.</summary>
    async void SaveFiles(Conversation c, ChatLine line)
    {
        if (!settings.AutoSave || line.Hidden) return;
        var left = settings.AutoSaveMB * 1024L * 1024;
        foreach (var f in line.Files.Where(f => f is { Incoming: true, Picture: false, IsFolder: false, State: FileState.Waiting }))
        {
            if (f.Size > left) continue;
            left -= f.Size;
            try { Directory.CreateDirectory(settings.SaveFolder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { f.Fail($"Not saved. {ex.Message}"); return; }
            await client.DownloadAsync(Sender(c, f), f, settings.SaveFolder, most: f.Size);
        }
    }

    // --- Files

    void AttachFiles_Click(object sender, RoutedEventArgs e)
    {
        // Windows has no window for both. This one gives the name back as it is, so it can stand for the folder that is open.
        const string Whole = "This whole folder";
        var dialog = new OpenFileDialog
        {
            Multiselect = true, CheckFileExists = false, ValidateNames = false, FileName = Whole,
            Title = "Choose files, or open a folder and click Open to attach all of it"
        };
        if (dialog.ShowDialog(this) != true) return;
        if (Path.GetFileName(dialog.FileName) != Whole) { Attach(dialog.FileNames); return; }
        var folder = Path.GetDirectoryName(dialog.FileName)!;
        // Open is quickly clicked by mistake, and the window starts in the folder used last.
        if (MessageWindow.Ask(this, $"Attach this whole folder with everything in it?\n\n{folder}", Title))
            Attach([folder]);
    }

    void Mark_Click(object sender, RoutedEventArgs e)
    {
        if (Current is { } c && (sender as FrameworkElement)?.DataContext is FileItem f) Mark(c, f);
        Input.Focus();
    }

    /// <summary>Lets the user draw on an attached picture, which is our own copy.</summary>
    /// <param name="captured">It was taken just now, so Cancel drops it, as in the original.</param>
    void Mark(Conversation c, FileItem f, bool captured = false)
    {
        try
        {
            BitmapSource picture;
            using (var file = File.OpenRead(f.Path)) picture = BitmapDecoder.Create(file, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            var window = new MarkWindow(picture, captured) { Owner = this };
            var done = window.ShowDialog() == true;
            var at = c.Attached.IndexOf(f);
            if (at < 0 || !(done ? window.Marked is not null : captured)) return;
            if (done) c.Attached[at] = FileItem.Offer(c.NextFileId++, Pictures.Save(pictures, window.Marked!), picture: true);
            else c.Attached.RemoveAt(at);
            File.Delete(f.Path);
            if (window.Again) Capture_Click(this, new());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or OutOfMemoryException)
        {
            MessageWindow.Show(this, $"Could not mark the picture.\n\n{ex.Message}", Title);
        }
    }

    void Detach_Click(object sender, RoutedEventArgs e)
    {
        if (Current is { } c && (sender as FrameworkElement)?.DataContext is FileItem f && c.Attached.Remove(f) && f.Picture) // our own copy
            try { File.Delete(f.Path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    void Chat_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    void Chat_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        e.Handled = true;
        Attach(paths);
    }

    void Attach(string[] paths)
    {
        foreach (var path in paths) Attach(path);
    }

    void Attach(string path, bool picture = false)
    {
        if (Current is not { } c || c.Attached.Any(f => f.Path == path)) return;
        try { c.Attached.Add(FileItem.Offer(c.NextFileId++, path, picture)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageWindow.Show(this, $"Could not attach {path}\n\n{ex.Message}", Title);
        }
    }

    void File_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } c || (sender as FrameworkElement)?.DataContext is not FileItem file) return;
        switch (file.State)
        {
            case FileState.Moving:
                file.Cancel();
                break;
            case FileState.Done:
                Process.Start("explorer.exe", $"/select,\"{file.Path}\"");
                break;
            case var _ when file.Picture:
                if (c.Lines.FirstOrDefault(l => l.Files.Contains(file)) is { } line) _ = FetchPictureAsync(c, line, file);
                break;
            default:
                var dialog = new OpenFolderDialog { Title = $"Choose where to save {file.Name}", InitialDirectory = saveFolder };
                if (dialog.ShowDialog(this) != true) return;
                saveFolder = dialog.FolderName;
                _ = client.DownloadAsync(Sender(c, file), file, saveFolder);
                break;
        }
    }
}

public class Conversation : INotifyPropertyChanged
{
    public Conversation(Peer peer, bool online)
    {
        (Peer, Online) = (peer, online);
        Attached.CollectionChanged += (_, _) => Changed();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public Peer Peer { get; private set; }
    public bool Online { get; private set; }
    public int Unread { get; private set; }
    public bool HasUnread => Unread > 0;
    public ObservableCollection<ChatLine> Lines { get; } = [];
    /// <summary>Files chosen for the next message.</summary>
    public ObservableCollection<FileItem> Attached { get; } = [];
    public bool HasAttached => Attached.Count > 0;
    public int NextFileId { get; set; } = 1;
    public bool SendingWaiting { get; set; }
    /// <summary>The newest message from them that we have not read yet, and the one they must still be told we read. 0 = none.</summary>
    public uint LastNo { get; set; }
    public uint OwesRead { get; set; }
    /// <summary>The message that the next one answers.</summary>
    public ChatLine? ReplyTo { get; set { field = value; Changed(); } }
    public bool HasReply => ReplyTo is not null;
    public string ReplyWho => ReplyTo is { Mine: true } ? "You" : Name;
    public string ReplyText => ReplyTo?.Summary.ReplaceLineEndings(" ") ?? "";
    // Only real changes are announced. Each one can move the person in the list, which selects them again, and so on without end.
    /// <summary>This chat is open now.</summary>
    public bool Opened { get; set { if (field == value) return; field = value; Changed(); } }
    public bool HasGroup => Peer.Group.Trim() != "";
    public string GroupName => HasGroup ? Peer.Group.Trim() : "No group";
    /// <summary>For sorting: "accounts" and "Accounts" are one group.</summary>
    public string GroupKey => GroupName.ToUpper();
    /// <summary>They wrote, and it was not read or their chat is still open. Listed above the others.</summary>
    public bool IsNew { get; set { if (field == value) return; field = value; Changed(); } }
    public const string NewSection = "New messages";
    /// <summary>The heading in the list.</summary>
    public string Section => ByGroup ? GroupName : IsNew ? NewSection : IsPinned ? PinnedSection : "Recent";
    /// <summary>People are listed under their groups.</summary>
    public static bool ByGroup { get; set; } = true;
    /// <summary>The user keeps them at the top.</summary>
    public bool IsPinned { get; set { if (field == value) return; field = value; Changed(); } }
    public const string PinnedSection = "Pinned";
    public DateTime Latest => Lines.LastOrDefault()?.Time ?? DateTime.MinValue;
    public static string OwnGroup { get; set; } = "";
    public int GroupPlace => !HasGroup ? 2 : GroupKey == OwnGroup.Trim().ToUpper() ? 0 : 1;
    public static bool ShowAddress { get; set; }

    /// <summary>Not a person, but a message being written to several.</summary>
    public static Conversation ForSeveral() => new(new Peer("", "", "", "", new(System.Net.IPAddress.None, 0), true, true, true), online: true) { IsSeveral = true };
    public bool IsSeveral { get; private init; }
    public bool IsOne => !IsSeveral;
    string chosen = "";

    public void Choose(List<Conversation> all)
    {
        var open = all.Where(c => c.Online && !c.Peer.Encrypts).Select(c => c.Name).ToList();
        chosen = $"{string.Join(", ", all.Select(c => c.Online ? c.Name : $"{c.Name} (offline)"))}\nEveryone gets the message in their own chat."
            + (open.Count > 0 ? $" Not encrypted for {string.Join(", ", open)}." : "");
        SetPeer(Peer with { Nick = all.Count == 1 ? "1 person" : $"{all.Count} people" }, online: true);
    }

    /// <summary>Every word is part of the name, PC or group.</summary>
    public bool Matches(string words) => words.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .All(w => $"{Name}\n{Peer.Host}\n{Peer.Group}".Contains(w, StringComparison.CurrentCultureIgnoreCase));

    public string Name => Crypto.PlainName(Peer.Nick);
    /// <summary>Our own <see cref="Peer.Key"/>, to know the chat with ourselves.</summary>
    public static string OwnKey { get; set; } = "";
    public bool IsMe => Peer.Key == OwnKey;
    public string Title => IsMe ? $"{Name} (You)" : Name;
    public string Security => !Online ? "Offline, messages are sent when they are back"
        : Peer.Encrypts ? "Encrypted"
        : "Not encrypted: their app does not support it, so others on the network could read this";
    public string Info => IsSeveral ? chosen : IsMe ? "Message yourself" : string.Join(" · ", new[] { !Online ? "" : Peer.Away ? "Away" : "Online", ShowAddress && Online ? Peer.EndPoint.Address.ToString() : "", Peer.Group, ShowsLock ? "" : Security }.Where(s => s != ""))
        + (ShowsLock ? " ·" : "");
    /// <summary>"Encrypted" follows with a lock in front.</summary>
    public bool ShowsLock => IsOne && !IsMe && Online && Peer.Encrypts;

    // --- How the person looks in the list
    public string Place => Peer.Group == "" ? Peer.Host : $"{Peer.Group} · {Peer.Host}";
    static readonly string[] Colors = ["#0067C0", "#107C41", "#8E3A9D", "#B4460F", "#A4262C", "#00707A"];
    public string Color => Colors[Name.Sum(ch => ch) % Colors.Length];
    public System.Windows.Media.ImageSource? Picture { get; set { field = value; Changed(); } }
    public bool HasPicture => Picture is not null;
    public string Initial => Name == "" ? "?" : StringInfo.GetNextTextElement(Name).ToUpper();
    public string StatusText => !Online ? "offline" : Peer.Away ? "away" : "online";
    public string StatusColor => Peer.Away ? "#F5A623" : "#25C063";
    public string ListName => Online && Peer.Away ? $"{Title} (away)" : Title;
    public string LastTime => Lines.LastOrDefault() is not { } l ? "" : l.Time.Date == DateTime.Today ? l.Clock : l.Day;
    public string Preview => Lines.LastOrDefault() is not { } l ? Peer.Host
        : (l.Mine ? "You: " : "") + l.Summary.ReplaceLineEndings(" ");

    // What screen readers announce for the list item.
    public override string ToString() => $"{Name}, {StatusText}{(HasUnread ? $", {Unread} unread" : "")}";

    public void Add(ChatLine line)
    {
        line.Follow(Lines.LastOrDefault());
        Lines.Add(line);
        Changed();
    }

    /// <summary>Puts older messages in between, by time.</summary>
    public void Merge(IEnumerable<ChatLine> older)
    {
        var all = Lines.Concat(older).OrderBy(l => l.Time).ToList();
        Lines.Clear();
        foreach (var l in all) Add(l);
    }

    public void Refresh()
    {
        Changed();
        foreach (var l in Lines) l.Changed();
    }

    public void SetPeer(Peer p, bool online) { (Peer, Online) = (p, online); Changed(); }
    public void AddUnread() { Unread++; IsNew = true; Changed(); }
    public void MarkRead() { if (Unread == 0) return; Unread = 0; Changed(); }
    void Changed() => PropertyChanged?.Invoke(this, new(null));
}

public class ChatLine(bool mine, string text, IReadOnlyList<FileItem> files) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public bool Mine { get; } = mine;
    public string Text { get; } = text;
    /// <summary>The message without the part that it answers.</summary>
    public string Body { get; } = Split(text).Body;
    public string Quote { get; } = Split(text).Quote;
    public bool HasQuote => Quote != "" && !Hidden;
    // ponytail: "name: text" as Reply writes it. The original quotes without a name, so there "Note: x" shows "Note" as one.
    int NameEnd => Quote.IndexOf(": ") is > 0 and <= 40 and var at && !Quote[..at].Contains('\n') ? at : 0;
    public bool HasQuoteWho => NameEnd > 0;
    public string QuoteWho => Quote[..NameEnd];
    public string QuoteText => HasQuoteWho ? Quote[(NameEnd + 2)..] : Quote;
    public bool HasText => Body != "" && !Hidden;
    public bool CanForward => HasText || ShownFiles.Count > 0;
    /// <summary>It has links or emoji, which a plain text box cannot show.</summary>
    public bool IsRich { get; } = Links.In(Split(text).Body) || Emoji.In(Split(text).Body);
    public string Summary => Hidden ? "Sealed message" : string.Join("\n", Files.Select(f => f.Label).Prepend(Body).Where(s => s != ""));

    /// <summary>An answer starts with the lines it answers, each with a > in front, as in the original.</summary>
    public static (string Quote, string Body) Split(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var quoted = lines.TakeWhile(l => l.StartsWith('>')).ToList();
        var body = string.Join("\n", lines.Skip(quoted.Count)).TrimStart('\n');
        return quoted.Count == 0 || body.Trim() == "" ? ("", text) : (string.Join("\n", quoted.Select(l => l[1..].TrimStart())), body);
    }

    /// <param name="seal">The answer is sealed too, so it can repeat a sealed text.</param>
    public static string Reply(string name, ChatLine to, string text, bool seal = false)
    {
        if (text == "") return ""; // only a picture or file
        var about = to.Sealed && to.Opened == "" && !seal ? "Sealed message" : to.Summary.ReplaceLineEndings(" "); // the other side may not have opened ours yet
        if (about.Length > 150) about = about[..(char.IsHighSurrogate(about[149]) ? 149 : 150)] + "…";
        return $"> {name}: {about}\n{(text.StartsWith('>') ? "\n" : "")}{text}";
    }

    public IReadOnlyList<FileItem> Files { get; } = files;
    public IReadOnlyList<FileItem> ShownFiles => Hidden ? [] : Files;
    public bool HasFiles => ShownFiles.Count > 0;
    /// <summary>Its text is in a box where it can be selected.</summary>
    public bool CanSelect { get; private set; }
    public void LetSelect() { if (CanSelect) return; CanSelect = true; PropertyChanged?.Invoke(this, new(nameof(CanSelect))); }
    public uint No { get; init; }
    public bool Sealed { get; init; }
    /// <summary>When a sealed message was opened, as text. Empty until then.</summary>
    public string Opened { get; set; } = "";
    /// <summary>The app at the other end, as <see cref="Conversation.Peer"/> was then. Null = not saved yet.</summary>
    public Peer? With { get; set; }
    /// <summary>A sealed message to us that we have not opened yet.</summary>
    public bool Hidden => !Mine && Sealed && Opened == "";
    /// <summary>We opened it, but the sender does not know yet.</summary>
    public bool OwesNotice { get; set; }
    public bool ToSeveral { get; init; }
    /// <summary>It is in the history file.</summary>
    public bool Stored { get; set; }
    /// <summary>Kept as a favourite, to find it again in the history.</summary>
    public bool Starred { get; set { field = value; Changed(); } }
    public const string Waiting = "Waiting until they are online";
    public bool IsWaiting => Mine && Status == Waiting;
    public bool NotSent => Mine && Status.StartsWith("Not sent");
    /// <summary>From the history, without the files it had.</summary>
    public bool Partly { get; init; }
    /// <summary>All of it is still here. What came from the history has only copies of its pictures.</summary>
    public bool CanSendAgain => NotSent && !Partly && Files.All(f => !f.Incoming);
    public DateTime Time { get; init; } = DateTime.Now;
    /// <summary>First message of its day, so the date is shown above it.</summary>
    public bool StartsDay { get; private set; }
    /// <summary>First message after one from the other side.</summary>
    public bool StartsGroup { get; set; }
    public void Follow(ChatLine? before) => StartsGroup = (StartsDay = before?.Time.Date != Time.Date) || before!.Mine != Mine;
    /// <summary>The person's name, where messages of several people are mixed.</summary>
    public string Who { get; set; } = "";
    public bool HasWho => Who != "";
    public string Clock => ClockOf(Time);
    public static string ClockOf(DateTime t) => t.ToString("h:mm tt", CultureInfo.InvariantCulture).ToLowerInvariant();
    public string Day => (DateTime.Today - Time.Date).Days switch { 0 => "Today", 1 => "Yesterday", _ => Time.ToString("d MMM yyyy") };
    public string Status { get; set { field = value; Changed(); } } = "";
    /// <summary>One tick: still on this PC. Two: it arrived. Blue: it was read.</summary>
    public string Ticks => !Mine ? "" : IsRead || Status.StartsWith("Delivered") ? "✓✓" : IsWaiting ? "✓" : "";
    public bool HasTick => Ticks != "";
    public bool HasTwoTicks => Ticks == "✓✓";
    public bool IsRead => Mine && Opened != "";
    public string? Tip => IsRead ? $"{Status} · {Opened}" : Status == "" ? null : Status; // an empty text would show an empty box
    public string Mark => Status switch
    {
        _ when Mine && (Opened != "" || Status.StartsWith("Delivered")) => string.Join(" · ", new[]
        {
            Status.EndsWith("not encrypted") ? "Not encrypted" : "", !Sealed ? "" : Opened != "" ? Opened : "Not opened yet"
        }.Where(s => s != "")),
        _ when Mine && Status.StartsWith("Not ") => $"⚠ {Status}",
        _ => Status
    };

    public override string ToString() => $"{(Mine ? "You" : "They")}: {Summary} {Clock} {Status} {(IsRead ? Opened : Sealed && Mine ? Mark : "")}{(Starred ? " Starred" : "")}"; // for screen readers

    public void MarkOpened()
    {
        Opened = (Sealed ? "Opened " : "Read ") + (Time.Date == DateTime.Today ? "" : $"{DateTime.Now:d MMM} ") + ClockOf(DateTime.Now);
        Changed();
    }

    public void Changed() => PropertyChanged?.Invoke(this, new(null));
}
