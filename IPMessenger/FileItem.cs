using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows.Media;

namespace IPMessenger;

public enum FileState { Waiting, Moving, Done, Failed, Declined }

/// <summary>One file or folder attached to a message, either offered by us or offered to us.</summary>
public class FileItem : INotifyPropertyChanged
{
    const uint Folder = 0x2, Regular = 0x1, InText = 0x20, Position = 0x8;
    const char Separator = '\a';

    public event PropertyChangedEventHandler? PropertyChanged;

    public required int Id { get; init; }
    public required string Name { get; init; }
    public required bool IsFolder { get; init; }
    public required bool Incoming { get; init; }
    public long Size { get; init; }
    /// <summary>A PNG shown inside the message instead of a file to save.</summary>
    public bool Picture { get; init; }
    /// <summary>The original refuses larger ones, and neither do we fetch them unasked.</summary>
    public bool FitsInText => Picture && Size is > 0 and <= 10 * 1024 * 1024;
    public uint PacketNo { get; init; }

    /// <summary>Outgoing: what we share. Incoming: where it was saved.</summary>
    public string Path { get; private set; } = "";
    /// <summary>Incoming: the offer was encrypted, so the download must be too. Outgoing: how it was downloaded.</summary>
    public bool Encrypted { get; private set; }
    public FileState State { get; private set; }
    public string Error { get; private set; } = "";

    long moved, shown;
    CancellationTokenSource? cancel;
    WeakReference<ImageSource>? image;

    public static FileItem Offer(int id, string path, bool picture = false)
    {
        path = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));
        var folder = Directory.Exists(path);
        return new FileItem
        {
            Id = id, Path = path, IsFolder = folder, Picture = picture, Incoming = false, Size = folder ? 0 : new FileInfo(path).Length,
            Name = System.IO.Path.GetFileName(path) is { Length: > 0 } n ? n : path[..1] // a whole drive: "D"
        };
    }

    /// <summary>A picture from an earlier session.</summary>
    public static FileItem Kept(string path) => new()
    {
        Id = 0, Name = System.IO.Path.GetFileName(path), Path = path, Size = new FileInfo(path).Length,
        IsFolder = false, Picture = true, Incoming = true, State = FileState.Done
    };

    /// <summary>In the chat with ourselves nobody has to save it. It stays where it is.</summary>
    public FileItem ForMyself() => new()
    {
        Id = Id, Name = Name, Path = Path, Size = Size, IsFolder = IsFolder, Picture = Picture, Incoming = true, State = FileState.Done
    };

    // --- Wire format of the list after a message: "id:name:size:mtime:attr:\a" (hex, except the id).
    // Pictures have ":8=position in the text" after the attr

    /// <param name="textLength">Pictures go after the text. Null: their app can't show them, so they are sent as files.</param>
    public static string ToOffer(IEnumerable<FileItem> files, int? textLength = null) => string.Concat(files.Select((f, i) =>
        $"{f.Id}:{f.Name.Replace(":", "::")}:{f.Size:x}:{Unix(Directory.GetLastWriteTimeUtc(f.Path)):x}:{(f.IsFolder ? $"{Folder:x}" : f.FitsInText && textLength is { } at ? $"{InText:x}:{Position:x}={at + i:x}" : $"{Regular:x}")}:{Separator}"));

    public static List<FileItem> ParseOffer(string list, uint packetNo, bool encrypted)
    {
        var files = new List<FileItem>();
        foreach (var part in list.Split(Separator).Take(1000))
        {
            var f = part.TrimStart(':').Replace("::", ";").Split(':');
            if (f.Length < 5 || !int.TryParse(f[0], out var id)
                || !long.TryParse(f[2], NumberStyles.HexNumber, null, out var size) || size < 0
                || !uint.TryParse(f[4], NumberStyles.HexNumber, null, out var attr)
                || (attr & 0xff) is not (Folder or Regular or InText)) continue;
            var picture = (attr & 0xff) == InText;
            files.Add(new FileItem
            {
                Id = id, Picture = picture, Name = picture ? Pictures.NewName() : FileWire.SafeName(f[1]), Size = size, IsFolder = (attr & 0xff) == Folder,
                Incoming = true, PacketNo = packetNo, Encrypted = encrypted
            });
        }
        return files;
    }

    public static long Unix(DateTime utc) => Math.Max(0, new DateTimeOffset(utc).ToUnixTimeSeconds());

    // --- State, changed from transfer threads

    public CancellationToken Start(CancellationToken appStop)
    {
        cancel = CancellationTokenSource.CreateLinkedTokenSource(appStop);
        (State, moved, shown, Error) = (FileState.Moving, 0, 0, "");
        Changed();
        return cancel.Token;
    }

    public void Cancel() => cancel?.Cancel();

    public void Progress(long bytes)
    {
        moved += bytes;
        if (Environment.TickCount64 - shown < 200) return;
        shown = Environment.TickCount64;
        Changed();
    }

    public void Finish(string path, bool encrypted) { (State, Path, Encrypted) = (FileState.Done, path, encrypted); Changed(); }
    public void Fail(string error) { (State, Error) = (FileState.Failed, error); Changed(); }
    public void OfferAgain() { (State, Error) = (FileState.Waiting, ""); Changed(); }
    public void Decline() { State = FileState.Declined; Changed(); }
    void Changed() => PropertyChanged?.Invoke(this, new(null));

    // --- Text for the window

    /// <summary>The picture, once we have it.</summary>
    public ImageSource? Image
    {
        get
        {
            if (!Picture || Incoming && State != FileState.Done) return null;
            if (image is not null && image.TryGetTarget(out var known)) return known;
            var loaded = Pictures.Load(Path);
            image = loaded is null ? null : new(loaded);
            return loaded;
        }
    }
    public bool HasImage => Image is not null;
    public bool HasRow => !HasImage;

    public string Label => Picture ? $"Picture ({Human(Size)})" : IsFolder ? $"{Name} (folder)" : $"{Name} ({Human(Size)})";
    public string Title => Picture ? "Picture" : Name;
    /// <summary>Where it is, for those who want to know.</summary>
    public string Place => Incoming && State == FileState.Done ? Path : Title;
    /// <summary>What its icon says. Empty = a page without letters.</summary>
    public string Kind => !IsFolder && System.IO.Path.GetExtension(Name) is { Length: > 1 and <= 5 } e ? e[1..].ToUpperInvariant() : "";
    public string KindColor => IsFolder ? "#D99A1C" : Picture ? "#7E57C2" : Kind switch
    {
        "PDF" => "#D93A32",
        "XLS" or "XLSX" or "XLSM" or "CSV" or "ODS" => "#1E7B45",
        "DOC" or "DOCX" or "RTF" or "ODT" => "#2B5FB4",
        "PPT" or "PPTX" or "PPS" or "PPSX" or "ODP" => "#C94A21",
        "ZIP" or "RAR" or "7Z" or "GZ" or "TAR" => "#8A6A1B",
        "JPG" or "JPEG" or "PNG" or "GIF" or "BMP" or "WEBP" or "HEIC" or "SVG" or "PSD" => "#7E57C2",
        "MP4" or "MKV" or "AVI" or "MOV" or "WMV" or "WEBM" => "#B8336A",
        "MP3" or "WAV" or "M4A" or "AAC" or "OGG" or "FLAC" or "WMA" => "#B85C00",
        _ => "#5F6E7D"
    };
    public string ShortDetails => IsFolder ? "Folder" : Kind == "" || Picture ? Human(Size) : $"{Human(Size)} · {Kind}";
    /// <summary>What is shown below the title.</summary>
    public string Details => string.Join(" · ", new[] { IsFolder ? "Folder" : Human(Size), Status }.Where(s => s != ""));
    public string Action => (Incoming, State) switch
    {
        (true, FileState.Waiting) => "Save",
        (true, FileState.Failed) => "Try again",
        (true, FileState.Done) => "Show in folder",
        (_, FileState.Moving) => "Cancel",
        _ => ""
    };
    public bool HasAction => Action != "";
    public string Status => (Incoming, State) switch
    {
        (true, FileState.Waiting) => "",
        (true, FileState.Moving) => "Receiving " + Amount,
        (true, FileState.Done) => "Saved",
        (true, _) => Error,
        (_, FileState.Waiting) => "Waiting for them to save it. Keep this app open.",
        (_, FileState.Moving) => "Sending " + Amount,
        (_, FileState.Done) => Encrypted ? "They saved it" : "They saved it. Their app downloaded it without encryption.",
        (_, FileState.Declined) => "They closed the message without saving it",
        _ => Error
    };
    string Amount => IsFolder || Size == 0 ? Human(moved) : $"{Math.Min(100, moved * 100 / Size)}% of {Human(Size)}";

    static string Human(long n) => n switch
    {
        < 1024 => $"{n} bytes",
        < 1024 * 1024 => $"{n / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{n / 1048576.0:0.#} MB",
        _ => $"{n / 1073741824.0:0.##} GB"
    };
}
