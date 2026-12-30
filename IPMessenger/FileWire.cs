using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace IPMessenger;

/// <summary>
/// A file transfer connection: optional AES-256-CTR encryption, a timeout when the other side goes silent, and
/// IPMsg's folder format. Every entry there is "headerSize:name:size:attr:extra=value:" followed by the content.
/// The protocol has no checksum on file content, so encryption hides files but cannot detect tampering.
/// </summary>
public sealed class FileWire(Stream net, CancellationToken stop) : IDisposable
{
    const uint TypeRegular = 1, TypeFolder = 2, TypeParent = 3;
    const string MTime = "14", CreateTime = "16";
    static readonly TimeSpan Silence = TimeSpan.FromSeconds(60);

    readonly byte[] buffer = new byte[64 * 1024], counters = new byte[64 * 1024], pad = new byte[64 * 1024];
    readonly byte[] iv = new byte[16];
    int padUsed;
    Aes? aes;

    public void Encrypt(byte[] key, uint packetNo)
    {
        aes = Aes.Create();
        aes.Key = key;
        Encoding.ASCII.GetBytes(packetNo.ToString(), iv);
        padUsed = pad.Length;
    }

    // --- Bytes

    void Apply(Span<byte> data)
    {
        if (aes is null) return;
        while (data.Length > 0)
        {
            if (padUsed == pad.Length)
            {
                for (var at = 0; at < counters.Length; at += 16)
                {
                    iv.CopyTo(counters, at);
                    for (var i = 15; i >= 0 && ++iv[i] == 0; i--) { }
                }
                aes.EncryptEcb(counters, pad, PaddingMode.None);
                padUsed = 0;
            }
            var n = Math.Min(data.Length, pad.Length - padUsed);
            for (var i = 0; i < n; i++) data[i] ^= pad[padUsed + i];
            padUsed += n;
            data = data[n..];
        }
    }

    async Task<T> Timed<T>(Func<CancellationToken, ValueTask<T>> io)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(Silence);
        try { return await io(limit.Token); }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new IOException("The other computer stopped responding."); }
    }

    async Task ReadExactAsync(Memory<byte> data)
    {
        for (var got = 0; got < data.Length;)
        {
            var rest = data[got..];
            var n = await Timed(t => net.ReadAsync(rest, t));
            if (n == 0) throw new IOException("The transfer was interrupted, or the file is no longer offered.");
            Apply(rest.Span[..n]);
            got += n;
        }
    }

    /// <summary>Encrypts <paramref name="data"/> in place and sends it.</summary>
    async Task WriteAsync(Memory<byte> data)
    {
        Apply(data.Span);
        await Timed(async t => { await net.WriteAsync(data, t); return 0; });
    }

    /// <summary>The receiver closes the connection once it has everything.</summary>
    public async Task WaitForCloseAsync() => await Timed(t => net.ReadAsync(buffer, t));

    // --- Sending

    /// <summary>Sends the content only, for apps that ask for a single file the old way.</summary>
    public async Task SendContentAsync(string path, long offset, long expectedSize, Action<long> moved)
    {
        await using var file = OpenRead(path);
        if (file.Length != expectedSize || offset < 0 || offset > file.Length) throw new IOException("The file has changed since it was attached.");
        file.Position = offset;
        await CopyOutAsync(file, file.Length - offset, moved);
    }

    public async Task SendTreeAsync(string path, string name, Encoding names, Action<long> moved)
    {
        if (Directory.Exists(path)) await SendFolderAsync(new DirectoryInfo(path), name);
        else await SendFileAsync(new FileInfo(path), name);

        async Task SendFolderAsync(DirectoryInfo dir, string dirName)
        {
            await SendHeaderAsync(dir, dirName, 0, TypeFolder);
            // Links are skipped: they can loop or lead outside the folder the user chose.
            foreach (var e in dir.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 })
                         .Where(e => e.LinkTarget is null))
            {
                stop.ThrowIfCancellationRequested();
                if (e is DirectoryInfo d) await SendFolderAsync(d, d.Name);
                else await SendFileAsync((FileInfo)e, e.Name);
            }
            await SendHeaderAsync(dir, ".", 0, TypeParent);
        }

        async Task SendFileAsync(FileInfo info, string fileName)
        {
            FileStream file;
            try { file = OpenRead(info.FullName); }
            catch (Exception ex) when (path != info.FullName && ex is IOException or UnauthorizedAccessException)
            {
                // Same as the original: one locked file must not stop the whole folder, but it must be visible.
                await SendHeaderAsync(info, fileName + " (Can't open)", 0, TypeRegular);
                return;
            }
            await using (file)
            {
                var size = file.Length;
                await SendHeaderAsync(info, fileName, size, TypeRegular);
                await CopyOutAsync(file, size, moved);
            }
        }

        async Task SendHeaderAsync(FileSystemInfo info, string entry, long size, uint type)
        {
            var bytes = names.GetBytes($"0000:{entry.Replace(":", "::")}:{size:x}:{type:x}:{MTime}={FileItem.Unix(info.LastWriteTimeUtc):x}:{CreateTime}={FileItem.Unix(info.CreationTimeUtc):x}:");
            Encoding.ASCII.GetBytes(bytes.Length.ToString("x4"), bytes);
            await WriteAsync(bytes);
        }
    }

    static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);

    async Task CopyOutAsync(FileStream file, long size, Action<long> moved)
    {
        while (size > 0)
        {
            var n = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(size, buffer.Length)), stop);
            if (n == 0) throw new IOException("The file became shorter while it was being sent.");
            await WriteAsync(buffer.AsMemory(0, n));
            size -= n;
            moved(n);
        }
    }

    // --- Receiving. Everything here comes from another computer and is not trusted.

    public async Task ReceiveContentAsync(string path, long size, DateTime? modified, Action<long> moved)
    {
        await using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous))
        {
            while (size > 0)
            {
                var part = buffer.AsMemory(0, (int)Math.Min(size, buffer.Length));
                await ReadExactAsync(part);
                await file.WriteAsync(part, stop);
                size -= part.Length;
                moved(part.Length);
            }
        }
        if (modified is { } m) File.SetLastWriteTimeUtc(path, m);
    }

    /// <summary>Receives one file or a whole folder into <paramref name="target"/>, a path from <see cref="Reserve"/>.</summary>
    public async Task ReceiveTreeAsync(string target, bool folder, Encoding names, Action<long> moved, long most = long.MaxValue)
    {
        var dirs = new Stack<string>();
        while (true)
        {
            var (name, size, type, modified) = await ReadHeaderAsync(names);
            if (!folder)
            {
                if (type is TypeFolder or TypeParent) throw new InvalidDataException("Expected a file but got a folder.");
                if (size > most) throw new InvalidDataException("It is larger than announced.");
                await ReceiveContentAsync(target, size, modified, moved);
                return;
            }
            if (type == TypeFolder)
            {
                var dir = dirs.Count == 0 ? target : FreePath(dirs.Peek(), name);
                Directory.CreateDirectory(dir);
                dirs.Push(dir);
            }
            else if (dirs.Count == 0) throw new InvalidDataException("The folder data is damaged.");
            else if (type == TypeParent)
            {
                dirs.Pop();
                if (dirs.Count == 0) return;
            }
            else await ReceiveContentAsync(FreePath(dirs.Peek(), name), size, modified, moved);
        }
    }

    async Task<(string Name, long Size, uint Type, DateTime? Modified)> ReadHeaderAsync(Encoding names)
    {
        var start = new byte[5];
        await ReadExactAsync(start);
        if (start[4] != ':' || !int.TryParse(Encoding.ASCII.GetString(start, 0, 4), NumberStyles.HexNumber, null, out var length) || length < 10)
            throw new InvalidDataException("The folder data is damaged.");
        var rest = new byte[length - 5];
        await ReadExactAsync(rest);
        var f = names.GetString(rest).Replace("::", ";").Split(':');
        if (f.Length < 3
            || !long.TryParse(f[1], NumberStyles.HexNumber, null, out var size) || size < 0
            || !uint.TryParse(f[2], NumberStyles.HexNumber, null, out var attr)) throw new InvalidDataException("The folder data is damaged.");
        DateTime? modified = null;
        foreach (var extra in f.Skip(3))
            if (extra.StartsWith(MTime + "=") && uint.TryParse(extra[3..], NumberStyles.HexNumber, null, out var t) && t > 0)
                modified = DateTimeOffset.FromUnixTimeSeconds(t).UtcDateTime;
        return (f[0], size, attr & 0xff, modified);
    }

    // --- Names

    /// <summary>Turns a name from the network into a single harmless file name: no paths, devices or hidden tricks.</summary>
    public static string SafeName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        // Text-direction marks can make "exe.jpg" out of "gpj.exe".
        var clean = string.Concat(name.Where(c => c is not ('\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069')))
            .Select(c => bad.Contains(c) ? '_' : c)).TrimEnd('.', ' ');
        if (clean.Length > 200) clean = clean[..150] + Path.GetExtension(clean) is { Length: <= 200 } s ? s : clean[..200];
        var stem = clean.Split('.')[0].TrimEnd().ToUpperInvariant();
        var device = stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
                     || stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && (char.IsDigit(stem[3]) || "¹²³".Contains(stem[3]));
        return clean.Length == 0 || device ? "_" + clean : clean;
    }

    static readonly Lock reserving = new();

    /// <summary>Creates an empty file or folder under a free name, so two downloads can never share a path.</summary>
    public static string Reserve(string dir, string name, bool folder)
    {
        lock (reserving)
        {
            var path = FreePath(dir, name);
            if (folder) Directory.CreateDirectory(path);
            else new FileStream(path, FileMode.CreateNew).Dispose();
            return path;
        }
    }

    /// <summary>A path for this name that does not exist yet: "report.pdf", then "report (2).pdf".</summary>
    static string FreePath(string dir, string name)
    {
        name = SafeName(name);
        var path = Path.Combine(dir, name);
        for (var i = 2; Path.Exists(path); i++)
            path = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}");
        return path;
    }

    public void Dispose()
    {
        aes?.Dispose();
        net.Dispose();
    }
}
