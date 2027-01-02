using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace IPMessenger;

public partial class HistoryWindow : Window
{
    const int Step = 300;
    readonly List<HistoryEntry> all;
    readonly Action<HistoryEntry> open;
    readonly Func<HistoryEntry, ChatLine> show;
    readonly Func<HistoryEntry, bool, bool> star;
    readonly DispatcherTimer pause = new() { Interval = TimeSpan.FromMilliseconds(250) }; // not on every key
    int most = Step;

    class Result(HistoryEntry entry, ChatLine line)
    {
        public HistoryEntry Entry { get; set; } = entry;
        public ChatLine Line { get; } = line;
        public string Who => Entry.Mine ? $"You to {Crypto.PlainName(Entry.Nick)}" : Crypto.PlainName(Entry.Nick);
        public string When => $"{Entry.Time:d MMM yyyy} {ChatLine.ClockOf(Entry.Time)}";
        public override string ToString() => $"{Who}, {When}: {Entry.Shown}{(Entry.Starred ? " Starred" : "")}"; // for screen readers
    }

    /// <param name="Key">Same as <see cref="Peer.Person"/>. Null = everyone.</param>
    record Person(string? Key, string Name) { public override string ToString() => Name; }

    readonly Dictionary<string, string> persons;
    string KeyOf(HistoryEntry e) => persons[History.PeerOf(e).Key];

    /// <param name="only">A <see cref="Peer.Key"/>. Show this person's messages first, or null for everyone's.</param>
    /// <param name="show">Makes the line that a chat would show.</param>
    /// <param name="star">Gives a message a star or takes it away. False if that failed.</param>
    public HistoryWindow(List<HistoryEntry> all, string? only, Func<HistoryEntry, ChatLine> show, Func<HistoryEntry, bool, bool> star, Action<HistoryEntry> open)
    {
        InitializeComponent();
        (this.all, this.show, this.star, this.open, persons) = (all, show, star, open, History.People(all));
        People.ItemsSource = all.GroupBy(KeyOf).Select(g => new Person(g.Key, $"{Crypto.PlainName(g.Last().Nick)} ({g.Last().Host})"))
            .OrderBy(p => p.Name).Prepend(new Person(null, "Everyone")).ToList();
        pause.Tick += (_, _) => Search();
        Closed += (_, _) => pause.Stop();
        ShowPerson(only);
    }

    public void ShowPerson(string? key)
    {
        if (key is not null) key = persons.GetValueOrDefault(key, key);
        People.SelectedItem = People.Items.Cast<Person>().FirstOrDefault(p => p.Key == key) ?? People.Items[0];
        Search();
    }

    void Words_TextChanged(object sender, TextChangedEventArgs e) { most = Step; pause.Stop(); pause.Start(); }

    void People_SelectionChanged(object sender, SelectionChangedEventArgs e) { most = Step; Search(); }

    void OnlyStarred_Click(object sender, RoutedEventArgs e) { most = Step; Search(); }

    void Results_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        StarButton.IsEnabled = Results.SelectedItem is not null;
        StarButton.Content = Results.SelectedItem is Result { Entry.Starred: true } ? "Remove _star" : "_Star";
    }

    void Star_Click(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is not Result r || !star(r.Entry, !r.Entry.Starred)) return;
        var at = all.FindIndex(x => ReferenceEquals(x, r.Entry));
        all[at] = r.Entry = r.Entry with { Starred = !r.Entry.Starred };
        r.Line.Starred = r.Entry.Starred;
        if (OnlyStarred.IsChecked == true) Search(); // it is not one of them any more
        else Results_SelectionChanged(sender, null!);
    }

    void Older_Click(object sender, RoutedEventArgs e)
    {
        var oldest = (Results.Items[0] as Result)?.Entry;
        most += Step;
        Search();
        GoTo(Results.Items.Cast<Result>().First(r => r.Entry == oldest)); // the older ones are right above it
    }

    /// <summary>Waits until the new list is there. The second time counts: only then the heights around it are known.</summary>
    void GoTo(Result r) => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
    {
        Results.ScrollIntoView(r);
        Results.UpdateLayout();
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => Results.ScrollIntoView(r));
    });

    void Search()
    {
        pause.Stop();
        var key = (People.SelectedItem as Person)?.Key;
        var found = History.Find(all, Words.Text).Where(e => (key is null || KeyOf(e) == key) && (OnlyStarred.IsChecked != true || e.Starred)).Take(most + 1).ToList();
        var more = found.Count > most;
        Older.Visibility = more ? Visibility.Visible : Visibility.Collapsed;
        Hint.Text = found.Count == 0 ? OnlyStarred.IsChecked == true && !all.Any(e => e.Starred) ? "No message has a star yet. Right-click one in a chat, and choose Star." : "No messages found."
            : more ? $"The newest {most} messages"
            : found.Count == 1 ? "1 message" : $"{found.Count} messages";
        var results = found.Take(most).Reverse().Select(e => new Result(e, show(e))).ToList(); // like a chat, the newest at the bottom
        for (var i = 0; i < results.Count; i++)
        {
            var (line, before) = (results[i].Line, i == 0 ? null : results[i - 1]);
            line.Follow(before?.Line);
            if (key is not null) continue;
            line.Who = results[i].Who;
            line.StartsGroup |= before is null || KeyOf(before.Entry) != KeyOf(results[i].Entry);
        }
        Results.ItemsSource = results;
        if (results.Count > 0) GoTo(results[^1]);
    }

    void Open_Click(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is not Result r) return;
        Close();
        open(r.Entry);
    }

    void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is not Result r) return;
        try { Clipboard.SetText(r.Entry.Shown); }
        catch (System.Runtime.InteropServices.ExternalException) { Hint.Text = "Another program is using the clipboard. Try again."; }
    }

    void Picture_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is FileItem f) MainWindow.OpenPicture(this, f);
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();
}
