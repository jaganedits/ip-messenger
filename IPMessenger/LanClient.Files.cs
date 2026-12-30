using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace IPMessenger;

/// <summary>File transfer: the receiver connects over TCP (same port number) and asks for a file we offered.</summary>
public sealed partial class LanClient
{
    sealed class Share(Peer to, IReadOnlyList<FileItem> files)
    {
        public Peer To => to;
        public IReadOnlyList<FileItem> Files => files;
        readonly HashSet<uint> usedRequests = [];

        /// <summary>Reserves a file for one download at a time. A request number works once, which stops replays.</summary>
        public FileItem? Take(int id, uint requestNo, out CancellationToken token, CancellationToken stop)
        {
            lock (this)
            {
                token = default;
                var item = files.FirstOrDefault(f => f.Id == id && f.State is FileState.Waiting or FileState.Failed);
                if (item is null || !usedRequests.Add(requestNo)) return null;
                token = item.Start(stop);
                return item;
            }
        }

        public void Decline()
        {
            lock (this)
                foreach (var f in files.Where(f => f.State is FileState.Waiting or FileState.Failed)) f.Decline();
        }
    }

    readonly TcpListener files;
    readonly CancellationTokenSource stop = new();
    readonly ConcurrentDictionary<uint, Share> shares = new();
    readonly SemaphoreSlim requests = new(32);

    // --- Giving files

    async Task ServeFilesAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await files.AcceptTcpClientAsync(stop.Token); }
            catch (SocketException) { continue; }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or InvalidOperationException) { return; }
            _ = Task.Run(() => ServeAsync(c));
        }
    }

    async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        FileItem? item = null;
        try
        {
            Packet? p;
            // Strangers can connect too, so limit how many and how long until a valid request arrives.
            if (!requests.Wait(0)) return;
            try { p = await ReadRequestAsync(client.GetStream()); }
            finally { requests.Release(); }
            if (p is null || p.Mode is not (Cmd.GetFile or Cmd.GetFolder)) return;

            var from = (IPEndPoint)client.Client.RemoteEndPoint!;
            var sender = Identify(p, from);
            var body = p.Body;
            if (p.Has(Cmd.Encrypt))
            {
                if (!keys.TryGetValue(sender.Key, out var senderKey)
                    || Crypto.Open(p.Body, p.No, p.Encoding, senderKey, key) is not { } opened) return;
                body = opened;
            }

            // "offerNo:fileId[:offset][:capa:aesKey:requestNo]", all hex. The offset is only there for GetFile.
            var f = body.Split(':');
            if (f.Length < 2 || !Hex(f[0], out var offer) || !Hex(f[1], out var id) || !shares.TryGetValue((uint)offer, out var share)
                || share.To.Key != sender.Key) return;
            // Whoever gets encrypted messages must prove who they are; older apps are recognised by address.
            if (share.To.Encrypts ? !p.Has(Cmd.Encrypt) : !share.To.EndPoint.Address.Equals(from.Address)) return;

            var next = 2;
            long offset = 0;
            if (p.Mode == Cmd.GetFile && (f.Length <= next || !Hex(f[next++], out offset))) return;
            byte[]? aesKey = null;
            if (p.Has(Cmd.Encrypt) && p.Has(Cmd.EncryptContent))
            {
                if (f.Length < next + 2 || !Hex(f[next], out var capa) || capa != Crypto.FileCapa || f[next + 1].Length != 64) return;
                aesKey = Convert.FromHexString(f[next + 1]);
            }

            item = share.Take((int)id, p.No, out var token, stop.Token);
            if (item is null) return;
            if (item.IsFolder && p.Mode == Cmd.GetFile) throw new IOException("Their app asked for this folder in a way it cannot be sent.");

            using var wire = new FileWire(client.GetStream(), token);
            if (aesKey is not null) wire.Encrypt(aesKey, p.No);
            if (p.Mode == Cmd.GetFile) await wire.SendContentAsync(item.Path, offset, item.Size, item.Progress);
            else await wire.SendTreeAsync(item.Path, item.Name, p.Encoding, item.Progress);
            client.Client.Shutdown(SocketShutdown.Send);
            await wire.WaitForCloseAsync();
            item.Finish(item.Path, aesKey is not null);
        }
        catch (OperationCanceledException) { item?.Fail("Cancelled. They can try again."); }
        catch (Exception ex) when (ex is IOException or SocketException or UnauthorizedAccessException or FormatException or InvalidOperationException)
        {
            item?.Fail($"Interrupted, they can try again. {ex.Message}");
        }
    }

    async Task<Packet?> ReadRequestAsync(NetworkStream net)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        var data = new byte[8192];
        var used = 0;
        try
        {
            while (used < data.Length)
            {
                var n = await net.ReadAsync(data.AsMemory(used), limit.Token);
                if (n == 0) break;
                used += n;
                if (data[used - 1] == 0) break;
                limit.CancelAfter(TimeSpan.FromSeconds(1)); // old apps leave out the final zero byte
            }
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
        return Packet.Parse(data.AsSpan(0, used));
    }

    static bool Hex(string text, out long value) => long.TryParse(text, NumberStyles.HexNumber, null, out value) && value >= 0;

    // --- Getting files

    /// <summary>Downloads an offered file or folder into <paramref name="folder"/>. The result is shown on the item.</summary>
    /// <param name="most">Largest single file to accept, whatever size was announced.</param>
    public Task DownloadAsync(Peer from, FileItem item, string folder, long most = long.MaxValue)
    {
        if (item.State is not (FileState.Waiting or FileState.Failed)) return Task.CompletedTask;
        var token = item.Start(stop.Token);
        return Task.Run(() => DownloadAsync(from, item, folder, most, token));
    }

    async Task DownloadAsync(Peer from, FileItem item, string folder, long most, CancellationToken token)
    {
        string? path = null;
        try
        {
            var asTree = item.IsFolder || item.Encrypted && !item.Picture; // encrypted single files also use the folder format, pictures don't
            var request = New((asTree ? Cmd.GetFolder : Cmd.GetFile) | (from.Utf8 ? Cmd.Utf8 : 0),
                $"{item.PacketNo:x}:{item.Id:x}:{(asTree ? "" : "0:")}");
            byte[]? aesKey = null;
            if (item.Encrypted)
            {
                if (await GetKeyAsync(from) is not { } peerKey) throw new IOException("Could not get their encryption key.");
                aesKey = RandomNumberGenerator.GetBytes(32);
                request = request with
                {
                    Command = request.Command | Cmd.Encrypt | Cmd.EncryptContent,
                    Body = Crypto.Seal($"{request.Body}{Crypto.FileCapa:x}:{Convert.ToHexStringLower(aesKey)}:{request.No:x}",
                        request.No, request.Encoding, peerKey, key)
                };
            }

            using var client = new TcpClient(AddressFamily.InterNetwork);
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                limit.CancelAfter(TimeSpan.FromSeconds(10));
                try { await client.ConnectAsync(from.EndPoint, limit.Token); }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new IOException("Their computer did not answer."); }
            }
            using var wire = new FileWire(client.GetStream(), token);
            await client.GetStream().WriteAsync(request.ToBytes(), token);
            if (aesKey is not null) wire.Encrypt(aesKey, request.No);

            path = FileWire.Reserve(folder, item.Name, item.IsFolder);
            if (asTree) await wire.ReceiveTreeAsync(path, item.IsFolder, request.Encoding, item.Progress, most);
            else await wire.ReceiveContentAsync(path, item.Size, null, item.Progress);
            item.Finish(path, item.Encrypted);
        }
        catch (OperationCanceledException) { CleanUp(); item.Fail("Cancelled"); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or SocketException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            CleanUp();
            item.Fail($"Not saved. {ex.Message}");
        }

        // An incomplete download is worse than none. Reserve() created this path, so everything in it is ours.
        void CleanUp()
        {
            try
            {
                if (path is null) return;
                if (item.IsFolder && Directory.Exists(path)) Directory.Delete(path, recursive: true);
                else if (!item.IsFolder) File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Files we offered that nobody has saved yet. They are lost for the receiver when we close.</summary>
    public int WaitingFiles => shares.Values.Sum(s => s.Files.Count(f => f.State is FileState.Waiting or FileState.Moving or FileState.Failed));
}
