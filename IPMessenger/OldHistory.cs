using System.IO;
using System.Runtime.InteropServices;

namespace IPMessenger;

/// <summary>Reads the message database of the original IP Messenger. It is never changed.</summary>
public static partial class OldHistory
{
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "IPMsg", "ipmsg.db");

    // The SQLite that is part of Windows 10 and later.
    const string Sqlite = "winsqlite3.dll";
    [LibraryImport(Sqlite, StringMarshalling = StringMarshalling.Utf8)] private static partial int sqlite3_open_v2(string file, out nint db, int flags, nint vfs);
    [LibraryImport(Sqlite)] private static partial int sqlite3_close_v2(nint db);
    [LibraryImport(Sqlite)] private static partial int sqlite3_busy_timeout(nint db, int ms);
    [LibraryImport(Sqlite)] private static partial nint sqlite3_errmsg16(nint db);
    [LibraryImport(Sqlite, StringMarshalling = StringMarshalling.Utf8)] private static partial int sqlite3_prepare_v2(nint db, string sql, int bytes, out nint query, nint tail);
    [LibraryImport(Sqlite)] private static partial int sqlite3_step(nint query);
    [LibraryImport(Sqlite)] private static partial int sqlite3_finalize(nint query);
    [LibraryImport(Sqlite)] private static partial long sqlite3_column_int64(nint query, int column);
    [LibraryImport(Sqlite)] private static partial nint sqlite3_column_text16(nint query, int column);
    const int ReadOnly = 1, Row = 100, Done = 101;

    const int Received = 1, AutoReply = 0x20000; // msg_tbl.flags

    // A received message lists its sender first, then the others who got it. 127.x is a PC writing to itself.
    const string Query = """
        select m.msg_id, m.flags, m.packet_no, t.flags, m.body, h.uid, h.host, h.nick, h.gname,
            (select group_concat(fname, char(10)) from file_tbl f where f.msg_id = m.msg_id),
            (select group_concat(fname, char(10)) from clip_tbl c where c.msg_id = m.msg_id)
        from msg_tbl m join msghost_tbl t on t.msg_id = m.msg_id join host_tbl h on h.host_id = t.host_id
        where (m.flags & 1 = 0 or t.idx = 0) and h.uid not like 'ipmsg-memo-%' and h.addr not like '127.%'
        order by m.msg_id
        """;

    /// <exception cref="IOException">The file is not there, in use or not a database of this kind.</exception>
    public static List<HistoryEntry> Read(string file)
    {
        var all = new List<HistoryEntry>();
        nint db = 0, query = 0;
        try
        {
            if (sqlite3_open_v2(file, out db, ReadOnly, 0) != 0) throw Problem();
            sqlite3_busy_timeout(db, 3000);
            if (sqlite3_prepare_v2(db, Query, -1, out query, 0) != 0) throw Problem();
            int step;
            while ((step = sqlite3_step(query)) == Row)
            {
                var flags = sqlite3_column_int64(query, 1);
                var mine = (flags & Received) == 0;
                var opened = sqlite3_column_int64(query, 3); // 0 = not sealed, 1 = not opened yet, otherwise when
                var user = Text(5);
                all.Add(new(TimeOf(sqlite3_column_int64(query, 0)), user, Text(6), Text(7) is { Length: > 0 } nick ? nick : user, mine, Text(4), List(9),
                    (flags & AutoReply) != 0 ? "Automatic reply" : "", No: (uint)sqlite3_column_int64(query, 2),
                    Sealed: mine && opened != 0, Opened: mine && opened > 1 ? $"Opened {TimeOf(opened):d MMM yyyy HH:mm}" : "",
                    Pictures: List(10) is { Length: > 0 } p ? p : null, Group: Text(8)));
            }
            if (step != Done) throw Problem();
            return all;
        }
        finally
        {
            sqlite3_finalize(query);
            sqlite3_close_v2(db);
        }

        string Text(int column) => Marshal.PtrToStringUni(sqlite3_column_text16(query, column)) ?? "";
        string[] List(int column) => Text(column).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        IOException Problem() => new(db == 0 ? "The database cannot be opened." : Marshal.PtrToStringUni(sqlite3_errmsg16(db)));
    }

    // The number of a message holds its time: seconds since 1970, then 10 bits of milliseconds, then 16 bits to keep it unique.
    static DateTime TimeOf(long id) => DateTimeOffset.FromUnixTimeSeconds(id >> 26).AddMilliseconds(Math.Min(id >> 16 & 1023, 999)).LocalDateTime;

    /// <summary>Copies messages that are not in our history yet, with the pictures that still exist. Returns the new ones, oldest first.</summary>
    public static List<HistoryEntry> Import(string file, History history, string pictures)
    {
        static (string, string, bool, DateTime, uint, string) Id(HistoryEntry e) => (e.User, e.Host, e.Mine, e.Time, e.No, e.Text);
        var known = history.Load().Select(Id).ToHashSet();
        var added = Read(file).Where(e => known.Add(Id(e))).ToList();

        var store = Path.Combine(Path.GetDirectoryName(file)!, "ipmsg_img");
        var wanted = added.SelectMany(e => e.Pictures ?? []).Select(Path.GetFileName).ToHashSet();
        if (wanted.Count > 0 && Directory.Exists(store))
        {
            Directory.CreateDirectory(pictures);
            foreach (var found in Directory.EnumerateFiles(store, "*.png", SearchOption.AllDirectories).Where(f => wanted.Contains(Path.GetFileName(f))))
                if (Path.Combine(pictures, Path.GetFileName(found)) is var copy && !File.Exists(copy)) File.Copy(found, copy);
        }
        history.AddAll(added);
        return added;
    }
}
