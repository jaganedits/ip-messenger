using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace IPMessenger;

/// <summary>One saved message. User and Host say whose conversation it belongs to. 
/// Sealed and Opened are for sealed messages. No is only there for messages that are saved again later. Pictures are names in the pictures folder.
/// ToSend are the paths of files in a message that still waits to be sent.</summary>
public record HistoryEntry(DateTime Time, string User, string Host, string Nick, bool Mine, string Text, string[] Files, string Status,
    uint No = 0, bool Sealed = false, string Opened = "", string[]? Pictures = null,
    string[]? ToSend = null, bool ToSeveral = false, string Group = "")
{
    /// <summary>What may be shown: not the text of a sealed message that was never opened.</summary>
    public string Shown => Sealed && !Mine && Opened == "" ? "Sealed message"
        : string.Join("\n", (Pictures ?? []).Select(_ => "Picture").Concat(Files).Prepend(Text).Where(s => s != ""));
}

/// <summary>A text file with one JSON message per line. It only ever grows at the end.</summary>
// ponytail: the whole file is read at startup, move to SQLite if it reaches hundreds of MB or needs search.
public class History(string path)
{
    static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }; // keeps Tamil etc. readable

    public static string PathFor(int port) => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "IP Messenger",
        port == LanClient.DefaultPort ? "history.jsonl" : $"history-{port}.jsonl");

    /// <summary>Whose conversation it is, as known from the history.</summary>
    public static Peer PeerOf(HistoryEntry e) => new(e.User, e.Host, e.Nick, e.Group ?? "", new(System.Net.IPAddress.None, 0), true, true, false);

    /// <summary>For each <see cref="Peer.Key"/> the <see cref="Peer.Person"/>, by the name they had last.</summary>
    public static Dictionary<string, string> People(IEnumerable<HistoryEntry> all) =>
        all.GroupBy(e => PeerOf(e).Key).ToDictionary(g => g.Key, g => PeerOf(g.Last()).Person);

    public void Add(HistoryEntry entry) => AddAll([entry]);

    public void AddAll(IReadOnlyCollection<HistoryEntry> entries)
    {
        if (entries.Count == 0) return;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        // The line break comes first, so a line cut off by a crash cannot spoil the next one.
        File.AppendAllText(path, string.Concat(entries.Select(e => "\n" + JsonSerializer.Serialize(e, Json))), new UTF8Encoding(false));
    }

    /// <summary>Messages that contain every word, in the text, file names or the person's name. Newest first.</summary>
    public static IEnumerable<HistoryEntry> Find(IReadOnlyList<HistoryEntry> all, string words)
    {
        var parts = words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return all.Reverse().Where(e => parts.All(w => e.Shown.Contains(w, StringComparison.CurrentCultureIgnoreCase)
            || Crypto.PlainName(e.Nick).Contains(w, StringComparison.CurrentCultureIgnoreCase)));
    }

    /// <summary>All readable messages, oldest first. Damaged lines are skipped, and stay in the file.</summary>
    public List<HistoryEntry> Load()
    {
        var all = new List<HistoryEntry>();
        var numbered = new Dictionary<(string, string, bool, uint, DateTime), int>(); // saved again after a change: the later line counts
        if (!File.Exists(path)) return all;
        foreach (var line in File.ReadLines(path))
        {
            try
            {
                if (JsonSerializer.Deserialize<HistoryEntry>(line, Json) is { User: not null, Host: not null, Nick: not null, Text: not null, Files: not null, Status: not null, Opened: not null } e)
                {
                    var id = (e.User, e.Host, e.Mine, e.No, e.Time);
                    if (e.No != 0 && numbered.TryGetValue(id, out var at)) { all[at] = e; continue; }
                    if (e.No != 0) numbered[id] = all.Count;
                    all.Add(e);
                }
            }
            catch (JsonException) { }
        }
        return [.. all.OrderBy(e => e.Time)]; // a sent message is saved once its result is known, so slightly late
    }
}
