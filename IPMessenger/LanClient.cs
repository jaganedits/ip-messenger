using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace IPMessenger;

public record Peer(string User, string Host, string Nick, string Group, IPEndPoint EndPoint, bool Utf8, bool Encrypts, bool TakesFiles, bool Away = false, bool TakesPictures = false)
{
    // Same identity rule as the original app: user + PC name, because one PC can have several IPs.
    public string Key => $"{User}\n{Host}".ToUpperInvariant();
    /// <summary>Someone who changes from the original to this app gets another key. Login, PC and name together stay.
    /// Login and PC are not enough: a PC can be passed on, and many are called alike.</summary>
    public string Person => $"{Crypto.PlainName(User)}\n{Host}\n{Crypto.PlainName(Nick)}".ToUpperInvariant();
}

/// <param name="Sealed">Hidden until the reader opens it. Then call <see cref="LanClient.TellOpenedAsync"/>.</param>
public record Message(uint No, string Text, bool Encrypted, List<FileItem> Files, bool Sealed, bool ToSeveral);

public enum SendResult { Delivered, NoReply, NoKey, NoFiles, TooLong }

/// <summary>
/// Finds IPMsg users on the LAN and exchanges messages with them, encrypted whenever the other app can.
/// Events are raised on the SynchronizationContext that called <see cref="RunAsync"/>.
/// </summary>
public sealed partial class LanClient : IDisposable
{
    public const int DefaultPort = 2425;
    public const int MaxMessageBytes = 23_000; // encrypted text grows by a third and must fit the original's 32 KB buffer
    const int Tries = 6, RetryMs = 750;        // original app's defaults

    readonly UdpClient udp;
    readonly RSA key;
    readonly string user, host;
    string nick, group = "";
    string? awayText;
    readonly Dictionary<string, DateTime> autoReplies = [];
    readonly IPEndPoint[]? fixedTargets;
    readonly int home;
    /// <summary>More places to announce ourselves, such as another office's broadcast address.</summary>
    public IPAddress[] Extra { get; set; } = [];
    readonly ConcurrentDictionary<string, Peer> peers = new();
    readonly ConcurrentDictionary<string, PeerKey> keys = new();
    readonly ConcurrentDictionary<string, (Peer Of, TaskCompletionSource Got)> keyRequests = new();
    readonly ConcurrentDictionary<uint, (Peer To, TaskCompletionSource Ack)> pending = new();
    const uint Abilities = Cmd.CapUtf8 | Cmd.Encrypt | Cmd.FileAttach | Cmd.CapEncryptedFiles | Cmd.CapEncryptedFileList | Cmd.CapPictures;
    readonly Dictionary<string, string> pictureIds = [], picturesWanted = []; // by Peer.Key
    readonly HashSet<(string, uint)> seen = [];
    readonly Queue<(string, uint)> seenOrder = [];
    uint lastNo = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public event Action<Peer>? PeerOnline;
    public event Action<Peer>? PeerOffline;
    public event Action<Peer, Message>? MessageReceived;
    /// <summary>Someone opened the sealed message with this number, or read our messages up to it. Can come more than once.</summary>
    public event Action<Peer, uint>? MessageOpened;
    /// <summary>Someone who is away answered automatically: sender, text, encrypted.</summary>
    public event Action<Peer, string, bool>? AutoReplyReceived;
    /// <summary>An encrypted message could not be decrypted or its signature is wrong. It is not acknowledged.</summary>
    public event Action<Peer>? MessageUnreadable;

    /// <summary>Someone's profile picture, a small JPEG that may come from anyone. Null = they removed it.</summary>
    public event Action<Peer, byte[]?>? PictureReceived;

    public const int MaxPictureBytes = 16_000; // travels in one packet, like a long message
    const string About = "IPMessenger 1.0", PictureMark = " picture=";

    /// <summary>Our profile picture. Only this app can show it, the original has none.</summary>
    public byte[]? Picture
    {
        get;
        set
        {
            if (PictureId(field) == PictureId(value)) return;
            field = value;
            Broadcast(Cmd.BrAbsence); // makes the others ask
        }
    }

    static string PictureId(byte[]? picture) => picture is null ? "" : Convert.ToHexString(SHA256.HashData(picture))[..16];

    /// <param name="targets">Where to announce ourselves. Null = broadcast on every network adapter.</param>
    /// <param name="home">The port that everyone uses, if ours is the one after it because the original runs on this PC too.</param>
    public LanClient(string user, string host, RSA key, IPEndPoint bind, IPEndPoint[]? targets = null, int home = 0)
    {
        (this.user, nick, this.host, this.key, fixedTargets) = (Crypto.SignedName(user, key), user, host, key, targets);
        udp = new UdpClient(AddressFamily.InterNetwork) { ExclusiveAddressUse = true, EnableBroadcast = true };
        udp.Client.ReceiveBufferSize = 1 << 20;
        // Windows otherwise fails the next receive when a peer's port is closed (SIO_UDP_CONNRESET).
        udp.Client.IOControl(unchecked((int)0x9800000C), [0, 0, 0, 0], null);
        try
        {
            udp.Client.Bind(bind);
            files = new TcpListener(bind.Address, LocalEndPoint.Port) { ExclusiveAddressUse = true };
            files.Start();
            this.home = home == 0 ? LocalEndPoint.Port : home;
        }
        catch { udp.Dispose(); throw; }
    }

    public IPEndPoint LocalEndPoint => (IPEndPoint)udp.Client.LocalEndPoint!;

    /// <summary>The original runs on this PC too. Others announce themselves only to its port, so we have to ask who is there.</summary>
    public bool Beside => LocalEndPoint.Port != home;

    public async Task RunAsync()
    {
        _ = Task.Run(ServeFilesAsync);
        Announce();
        while (true)
        {
            UdpReceiveResult r;
            try { r = await udp.ReceiveAsync(); }
            catch (ObjectDisposedException) { return; }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.OperationAborted) { return; }
            catch (SocketException) { continue; }
            if (stop.IsCancellationRequested) return; // closed while this one waited for its turn
            if (Packet.Parse(r.Buffer) is { } p) Handle(p, r.RemoteEndPoint);
        }
    }

    public void Announce() => Broadcast(Cmd.BrEntry);

    HashSet<string>? heard; // only while refreshing

    /// <summary>Asks who is there. People who do not answer, for example because their PC lost power, go offline.</summary>
    public async Task RefreshAsync()
    {
        if (heard is not null) return;
        heard = [];
        try
        {
            IEnumerable<Peer> Silent() => peers.Values.Where(x => !IsMe(x) && !heard.Contains(x.Key)).ToList();
            Announce();
            await Task.Delay(3000, stop.Token); // the original answers after a random pause, so not everyone talks at once
            foreach (var p in Silent()) TrySend(Entry(Cmd.BrEntry).ToBytes(), p.EndPoint); // the broadcast may have been lost
            await Task.Delay(3000, stop.Token);
            foreach (var p in Silent()) Leave(p.Key);
        }
        finally { heard = null; }
    }

    void Leave(string key)
    {
        if (!peers.TryRemove(key, out var gone)) return;
        pictureIds.Remove(key);
        sameApp.Remove(key);
        PeerOffline?.Invoke(gone);
    }

    /// <summary>Tells everyone our name, group and status.</summary>
    /// <param name="away">Automatic reply while away, or null when available.</param>
    public void SetProfile(string name, string group, string? away)
    {
        if ((name, group, away) == (nick, this.group, awayText)) return;
        (nick, this.group, awayText) = (name, group, away);
        autoReplies.Clear();
        Broadcast(Cmd.BrAbsence);
    }

    /// <summary>
    /// Sends a message, retrying until the peer confirms it. If the peer supports encryption but its key
    /// cannot be fetched, nothing is sent: it never falls back to plain text.
    /// </summary>
    /// <param name="no">From <see cref="NextNo"/>, to recognise the message in <see cref="MessageOpened"/>.</param>
    public async Task<SendResult> SendAsync(Peer to, string text, IReadOnlyList<FileItem>? attached = null,
        bool seal = false, bool toSeveral = false, uint no = 0)
    {
        text = text.ReplaceLineEndings("\n").Replace("\0", "");
        var list = "";
        if (attached is { Count: > 0 })
        {
            if (!to.TakesFiles) return SendResult.NoFiles;
            list = FileItem.ToOffer(attached, to.TakesPictures ? text.Length : null);
        }
        if (ByteCount(text) + ByteCount(list) > MaxMessageBytes) return SendResult.TooLong;

        PeerKey? peerKey = null;
        if (to.Encrypts && (peerKey = await GetKeyAsync(to)) is null) return SendResult.NoKey;

        var packet = New(Cmd.SendMsg | Cmd.SendCheck | Cmd.CapUtf8 | (to.Utf8 ? Cmd.Utf8 : 0)
            | (seal ? Cmd.Sealed | Cmd.ReadCheck : 0) | (toSeveral ? Cmd.Several : 0), text);
        if (no != 0) packet = packet with { No = no };
        if (list != "") packet = packet with { Command = packet.Command | Cmd.FileAttach, Ext = list };
        if (peerKey is not null)
            packet = packet with
            {
                Command = packet.Command | Cmd.Encrypt | (list != "" ? Cmd.CapEncryptedFileList : 0),
                Body = Crypto.Seal(list == "" ? text : $"{text}\0{list}", packet.No, packet.Encoding, peerKey, key),
                Ext = ""
            };
        var ack = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[packet.No] = (to, ack);
        if (attached is { Count: > 0 }) shares[packet.No] = new Share(to, attached);
        try
        {
            if (await RetryAsync(packet, to.EndPoint, ack.Task)) return SendResult.Delivered;
            shares.TryRemove(packet.No, out _);
            return SendResult.NoReply;
        }
        finally { pending.TryRemove(packet.No, out _); }
    }

    /// <summary>As last heard from them. Null if they are not online.</summary>
    public Peer? Online(Peer p) => peers.GetValueOrDefault(p.Key);

    /// <summary>The same person's other app on the same PC.</summary>
    public Peer? OtherApp(Peer p) => peers.Values.FirstOrDefault(x => x.Key != p.Key && x.Person == p.Person && x.EndPoint.Address.Equals(p.EndPoint.Address));

    /// <summary>They use this app too, so they understand that an ordinary message was read. The original only knows that for sealed ones.</summary>
    public bool RunsThisApp(Peer p) => sameApp.Contains(p.Key);
    readonly HashSet<string> sameApp = [];

    /// <summary>Tells the sender that their sealed message was opened, or that theirs up to this one were read. True once they confirm.</summary>
    public async Task<bool> TellOpenedAsync(Peer sender, uint no)
    {
        var packet = New(Cmd.ReadMsg | Cmd.ReadCheck | (sender.Utf8 ? Cmd.Utf8 : 0), no.ToString());
        var ack = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[packet.No] = (sender, ack);
        try { return await RetryAsync(packet, sender.EndPoint, ack.Task); }
        finally { pending.TryRemove(packet.No, out _); }
    }

    async Task<PeerKey?> GetKeyAsync(Peer of)
    {
        if (!keys.ContainsKey(of.Key))
            await RetryAsync(KeyRequest(of), of.EndPoint, ExpectKey(of));
        return keys.GetValueOrDefault(of.Key);
    }

    async Task<bool> RetryAsync(Packet packet, IPEndPoint to, Task answer)
    {
        var bytes = packet.ToBytes();
        for (var i = 0; i < Tries; i++)
        {
            TrySend(bytes, to);
            if (await Task.WhenAny(answer, Task.Delay(RetryMs)) == answer) return true;
        }
        return false;
    }

    Packet KeyRequest(Peer of) => New(Cmd.GetPubKey | (of.Utf8 ? Cmd.Utf8 : 0), Crypto.Capa.ToString("x"));

    Task ExpectKey(Peer of) => keyRequests.GetOrAdd(of.Key,
        _ => (of, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))).Got.Task;

    void Handle(Packet p, IPEndPoint from)
    {
        // A name with a key fingerprint always encrypts. Without the flag it is someone pretending to be them.
        if (p.Mode is Cmd.BrEntry or Cmd.AnsEntry or Cmd.BrAbsence or Cmd.BrExit or Cmd.SendMsg
            && !p.Has(Cmd.Encrypt) && Crypto.HasFingerprint(p.User)
            && !(p.Mode == Cmd.SendMsg && p.Has(Cmd.AutoRet))) return;

        switch (p.Mode)
        {
            case Cmd.BrEntry:
                TrySend(Entry(Cmd.AnsEntry | (p.Has(Cmd.CapUtf8) ? Cmd.Utf8 : 0)).ToBytes(), from);
                Upsert(p, from);
                break;
            case Cmd.AnsEntry or Cmd.BrAbsence:
                Upsert(p, from);
                break;
            case Cmd.BrExit:
                Leave(Identify(p, from).Key);
                break;
            case Cmd.RecvMsg or Cmd.AnsReadMsg:
                // Match by address first: confirmations use CP932, which garbles non-Japanese/Latin names.
                if (uint.TryParse(p.Body, out var no) && pending.TryGetValue(no, out var w)
                    && (w.To.EndPoint.Equals(from) || w.To.Key == Identify(p, from).Key)) w.Ack.TrySetResult();
                break;
            case Cmd.SendMsg:
                OnMessage(p, from);
                break;
            case Cmd.ReadMsg:
                if (uint.TryParse(p.Body, out var opened))
                    MessageOpened?.Invoke(peers.Values.FirstOrDefault(x => x.EndPoint.Equals(from)) ?? Identify(p, from), opened);
                if (p.Has(Cmd.ReadCheck)) Reply(from, Cmd.AnsReadMsg, p.No.ToString());
                break;
            case Cmd.ReleaseFiles:
                if (uint.TryParse(p.Body, out var offer) && shares.TryGetValue(offer, out var share) && share.To.Key == Identify(p, from).Key)
                    share.Decline();
                break;
            case Cmd.GetPubKey:
                Reply(from, Cmd.AnsPubKey, Crypto.PublicKeyText(key));
                break;
            case Cmd.AnsPubKey:
                OnKey(p, from);
                break;
            case Cmd.GetInfo:
                Reply(from, Cmd.SendInfo, Picture is null ? About : About + PictureMark + PictureId(Picture));
                break;
            case Cmd.SendInfo or Cmd.SendPicture:
                if (peers.Values.FirstOrDefault(x => x.EndPoint.Equals(from)) is { } about) OnPicture(about, p);
                break;
            case Cmd.GetPicture:
                if (Picture is not null) Reply(from, Cmd.SendPicture, Convert.ToBase64String(Picture));
                break;
            case Cmd.GetAwayText:
                Reply(from, Cmd.SendAwayText, awayText ?? "Not away");
                break;
        }
    }

    // ponytail: a lost packet means no picture until they are next heard from, retry here if that happens often.
    void OnPicture(Peer of, Packet p)
    {
        if (p.Mode == Cmd.SendInfo)
        {
            if (!p.Body.StartsWith("IPMessenger ")) return;
            if (sameApp.Add(of.Key)) PeerOnline?.Invoke(of); // it is known only now
            var id = p.Body.Split(PictureMark).ElementAtOrDefault(1) ?? "";
            if (id == pictureIds.GetValueOrDefault(of.Key, "")) return;
            if (id != "")
            {
                picturesWanted[of.Key] = id;
                TrySend(New(Cmd.GetPicture, "").ToBytes(), of.EndPoint);
                return;
            }
            pictureIds.Remove(of.Key);
            PictureReceived?.Invoke(of, null);
            return;
        }
        var data = new byte[MaxPictureBytes];
        if (!picturesWanted.TryGetValue(of.Key, out var wanted) || !Convert.TryFromBase64String(p.Body, data, out var size)
            || PictureId(data[..size]) != wanted) return;
        picturesWanted.Remove(of.Key);
        pictureIds[of.Key] = wanted;
        PictureReceived?.Invoke(of, data[..size]);
    }

    void OnMessage(Packet p, IPEndPoint from)
    {
        var sender = Identify(p, from);
        var (text, list) = (p.Body, p.Ext);
        if (p.Has(Cmd.Encrypt))
        {
            if (!keys.TryGetValue(sender.Key, out var senderKey))
            {
                // Without the sender's key the signature can't be checked. Ask for it; the sender will retry the message.
                _ = ExpectKey(sender);
                TrySend(KeyRequest(sender).ToBytes(), from);
                return;
            }
            if (Crypto.Open(p.Body, p.No, p.Encoding, senderKey, key) is not { } opened)
            {
                if (Remember(("unreadable " + sender.Key, p.No))) MessageUnreadable?.Invoke(sender);
                return;
            }
            var parts = opened.Split('\0');
            (text, list) = (parts[0], parts.ElementAtOrDefault(1) ?? "");
        }
        var isNew = Remember((sender.Key, p.No));
        // Repeats are acknowledged too: they mean our first acknowledgement was lost.
        if (p.Has(Cmd.SendCheck) && !p.Has(Cmd.Broadcast | Cmd.AutoRet))
            Reply(from, Cmd.RecvMsg, p.No.ToString());
        if (!isNew) return;

        if (!peers.ContainsKey(sender.Key) && !p.Has(Cmd.NoAddList | Cmd.Broadcast | Cmd.AutoRet))
            TrySend(Entry(Cmd.BrEntry).ToBytes(), from);
        if (p.Has(Cmd.AutoRet))
        {
            AutoReplyReceived?.Invoke(sender, text, p.Has(Cmd.Encrypt)); // never answered, or two away people would answer forever
            return;
        }
        if (awayText is not null && !p.Has(Cmd.Broadcast)) AutoReply(sender, p.Has(Cmd.Encrypt));
        MessageReceived?.Invoke(sender, new(p.No, text, p.Has(Cmd.Encrypt),
            p.Has(Cmd.FileAttach) ? FileItem.ParseOffer(list, p.No, p.Has(Cmd.Encrypt)) : [], p.Has(Cmd.Sealed), p.Has(Cmd.Several)));
    }

    /// <summary>Answers once in five minutes per person, not after every line of a chat.</summary>
    void AutoReply(Peer to, bool encrypt)
    {
        if (autoReplies.TryGetValue(to.Key, out var last) && DateTime.UtcNow - last < TimeSpan.FromMinutes(5)) return;
        autoReplies[to.Key] = DateTime.UtcNow;
        var packet = New(Cmd.SendMsg | Cmd.AutoRet | Cmd.CapUtf8 | (to.Utf8 ? Cmd.Utf8 : 0), awayText!);
        if (encrypt)
            packet = packet with { Command = packet.Command | Cmd.Encrypt, Body = Crypto.Seal(awayText!, packet.No, packet.Encoding, keys[to.Key], key) };
        TrySend(packet.ToBytes(), to.EndPoint);
    }

    void OnKey(Packet p, IPEndPoint from)
    {
        // Only keys we asked for. By address first, because this answer may carry a garbled CP932 name.
        var request = keyRequests.Values.FirstOrDefault(r => r.Of.EndPoint.Equals(from) || r.Of.Key == Identify(p, from).Key);
        if (request.Of is not { } of || Crypto.ParsePublicKey(p.Body) is not { } found || !Crypto.Matches(of.User, found.Rsa)) return;
        // The first key wins: a later, different key for the same name is not trusted.
        keys.TryAdd(of.Key, found);
        keyRequests.TryRemove(of.Key, out _);
        request.Got.TrySetResult();
    }

    Peer Identify(Packet p, IPEndPoint from)
    {
        var peer = new Peer(p.User, p.Host, p.User, "", from, p.Has(Cmd.CapUtf8 | Cmd.Utf8), p.Has(Cmd.Encrypt), false);
        return peers.TryGetValue(peer.Key, out var known) ? known : peer;
    }

    void Upsert(Packet p, IPEndPoint from)
    {
        var peer = new Peer(p.User, p.Host, p.Body.Length > 0 ? p.Body : p.User, p.Ext, from, p.Has(Cmd.CapUtf8), p.Has(Cmd.Encrypt), false);
        // Once someone encrypts, a forged entry must not switch them back to plain text.
        if (peers.TryGetValue(peer.Key, out var known) && known.Encrypts) peer = peer with { Encrypts = true };
        peer = peer with
        {
            TakesFiles = p.Has(Cmd.FileAttach)
                         && (!peer.Encrypts || p.Has(Cmd.CapEncryptedFileList) && p.Has(Cmd.CapEncryptedFiles)),
            Away = p.Has(Cmd.Away),
            TakesPictures = p.Has(Cmd.CapPictures)
        };
        // One app per address and port: whoever was there before is gone.
        foreach (var gone in peers.Values.Where(x => x.EndPoint.Equals(from) && x.Key != peer.Key).ToList()) Leave(gone.Key);
        peers[peer.Key] = peer;
        heard?.Add(peer.Key);
        PeerOnline?.Invoke(peer);
        TrySend(New(Cmd.GetInfo, "").ToBytes(), from); // the answer says if they have a profile picture
    }

    bool Remember((string, uint) id)
    {
        if (!seen.Add(id)) return false;
        seenOrder.Enqueue(id);
        if (seenOrder.Count > 1000) seen.Remove(seenOrder.Dequeue());
        return true;
    }

    public uint NextNo() => Interlocked.Increment(ref lastNo);

    public string User => user;
    public string Host => host;
    public bool IsMe(Peer p) => p.User == user && p.Host == host;

    Packet New(uint command, string body) => new(NextNo(), user, host, command, body);

    Packet Entry(uint command) => New(command | Abilities | (awayText is null ? 0 : Cmd.Away), nick) with { Ext = group };

    void Reply(IPEndPoint to, uint command, string body)
    {
        if (peers.Values.Any(x => x.Utf8 && x.EndPoint.Equals(to))) command |= Cmd.Utf8;
        TrySend(New(command, body).ToBytes(), to);
    }

    void Broadcast(uint command)
    {
        var bytes = Entry(command).ToBytes();
        foreach (var t in fixedTargets ?? []) TrySend(bytes, t);
        foreach (var port in new[] { home, home + 1 }.Where(x => x <= IPEndPoint.MaxPort)) // the second one is for those who run beside the original
            foreach (var t in (fixedTargets is null ? BroadcastTargets(port) : []).Concat(Extra.Select(x => new IPEndPoint(x, port)))) TrySend(bytes, t);
    }

    void TrySend(byte[] bytes, IPEndPoint to)
    {
        // An unreachable network shows up as "not delivered" through the missing acknowledgement.
        try { udp.Send(bytes, bytes.Length, to); }
        catch (SocketException) { }
    }

    // 255.255.255.255 only leaves through one adapter on Windows, so address each subnet directly.
    static IPEndPoint[] BroadcastTargets(int port) =>
        [.. NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address))
            .Select(a => new IPAddress(a.Address.GetAddressBytes()
                .Zip(a.IPv4Mask.GetAddressBytes(), (ip, mask) => (byte)(ip | ~mask)).ToArray()))
            .Append(IPAddress.Broadcast)
            .Distinct()
            .Select(ip => new IPEndPoint(ip, port))];

    public static int ByteCount(string text) => Encoding.UTF8.GetByteCount(text);

    public void Dispose()
    {
        Broadcast(Cmd.BrExit);
        stop.Cancel();
        files.Dispose();
        udp.Dispose();
    }
}
