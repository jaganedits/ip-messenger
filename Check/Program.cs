// Runs on this PC only (loopback): never announces to the network.
//   dotnet run --project Check            two of our clients talk to each other
//   dotnet run --project Check -- real    also starts the installed original IPMsg on private port 24251 and
//                                         exchanges encrypted messages with it (shows one popup).
//                                         The original saves these to your normal history in Documents\IPMsg.
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using IPMessenger;

var failed = 0;
void Check(string what, bool ok) { Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); if (!ok) failed++; }
static byte[] Crc(ReadOnlySpan<byte> data) // of a PNG block
{
    var c = ~0u;
    foreach (var x in data) { c ^= x; for (var k = 0; k < 8; k++) c = (c >> 1) ^ (0xEDB88320 & (uint)-(int)(c & 1)); }
    return BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder((int)~c));
}
static async Task<bool> Within(Task t, int ms = 3000) => await Task.WhenAny(t, Task.Delay(ms)) == t;

// --- Packet format
var p = Packet.Parse("1:100:shirouzu:jupiter:32:Hello"u8)!;
Check("spec example", p is { No: 100, User: "shirouzu", Host: "jupiter", Mode: Cmd.SendMsg, Body: "Hello" });
var entry = Packet.Parse(new Packet(1, "ஜெகன்", "PC:1", Cmd.BrEntry | Cmd.CapUtf8, "Nick", "Group").ToBytes())!;
Check("entry keeps Unicode names", entry is { User: "ஜெகன்", Host: "PC;1", Body: "Nick", Ext: "Group" });
var noGroup = Packet.Parse(new Packet(1, "ü", "h", Cmd.BrEntry | Cmd.CapUtf8, "n").ToBytes())!;
Check("entry without group", noGroup is { User: "ü", Body: "n", Ext: "" });
Check("text with colons, new lines and Unicode",
    Packet.Parse(new Packet(1, "u", "h", Cmd.SendMsg | Cmd.Utf8, "a:b\r\nவணக்கம் 👍").ToBytes())!.Body == "a:b\nவணக்கம் 👍");
var rnd = new Random(1);
var crashed = false;
for (var i = 0; i < 100_000; i++)
{
    var junk = Encoding.ASCII.GetBytes("1:1:u:h:16777217:x\0g\0\nUN:a\nNN:b");
    for (var k = 0; k < 4; k++) junk[rnd.Next(junk.Length)] = (byte)rnd.Next(256);
    try { Packet.Parse(junk.AsSpan(0, rnd.Next(junk.Length + 1))); } catch (Exception e) { crashed = true; Console.WriteLine(e); break; }
}
Check("damaged packets never crash the parser", !crashed);

// --- Encryption
using RSA keyA = RSA.Create(2048), keyB = RSA.Create(2048), keyEve = RSA.Create(2048);
var pubA = Crypto.ParsePublicKey(Crypto.PublicKeyText(keyA))!;
var pubB = Crypto.ParsePublicKey(Crypto.PublicKeyText(keyB))!;
var secret = Crypto.Seal("ரகசியம்: 50%", 42, Encoding.UTF8, pubB, keyA);
Check("encrypt and decrypt", Crypto.Open(secret, 42, Encoding.UTF8, pubA, keyB) == "ரகசியம்: 50%" && !secret.Contains("50%"));
Check("someone else's signature is refused", Crypto.Open(Crypto.Seal("hi", 42, Encoding.UTF8, pubB, keyEve), 42, Encoding.UTF8, pubA, keyB) is null);
Check("another packet number is refused", Crypto.Open(secret, 43, Encoding.UTF8, pubA, keyB) is null);
var refused = true;
for (var i = 0; i < 300; i++)
{
    var t = secret.ToCharArray();
    var at = rnd.Next(t.Length);
    t[at] = t[at] == 'A' ? 'B' : 'A';
    // Last base64 character may hold unused bits, so only a changed text counts as a failure.
    if (Crypto.Open(new string(t), 42, Encoding.UTF8, pubA, keyB) is { } got && got != "ரகசியம்: 50%") refused = false;
}
Check("tampered messages are refused", refused);
Check("unsigned or weak-cipher keys are refused", Crypto.ParsePublicKey(Crypto.PublicKeyText(keyA).Replace($"{Crypto.Capa:X}", "20002")) is null);
Check("name is tied to its key", Crypto.Matches(Crypto.SignedName("a", keyA), keyA) && !Crypto.Matches(Crypto.SignedName("a", keyA), keyEve));

// --- Two clients
IPEndPoint any = new(IPAddress.Loopback, 0);
var b = new LanClient("பாப்", "PC-B", keyB, any, []);
var a = new LanClient("alice", "PC-A", keyA, any, [b.LocalEndPoint]);
TaskCompletionSource<Peer> aSeesB = new(), bSeesA = new(), aLeft = new();
var inbox = new List<string>();
a.PeerOnline += x => aSeesB.TrySetResult(x);
b.PeerOnline += x => bSeesA.TrySetResult(x);
b.PeerOffline += x => aLeft.TrySetResult(x);
var encrypted = new List<bool>();
var unreadable = 0;
(Peer From, List<FileItem>? Files) offered = (null!, null);
b.MessageReceived += (f, m) => { var (t, e, x) = (m.Text, m.Encrypted, m.Files); lock (inbox) { inbox.Add(t); encrypted.Add(e); if (x.Count > 0) offered = (f, x); } };
b.MessageUnreadable += _ => unreadable++;
_ = b.RunAsync();
_ = a.RunAsync();
Check("both see each other", await Within(Task.WhenAll(aSeesB.Task, bSeesA.Task)));
var bob = await aSeesB.Task;
Check("message delivered encrypted", await a.SendAsync(bob, "hi வணக்கம்") == SendResult.Delivered && inbox.SequenceEqual(["hi வணக்கம்"]) && encrypted[^1]);
var big = new string('x', LanClient.MaxMessageBytes);
Check("largest message delivered", await a.SendAsync(bob, big) == SendResult.Delivered && inbox[^1] == big);

using (var raw = new UdpClient(any))
{
    var dup = new Packet(7, "carol", "PC-C", Cmd.SendMsg | Cmd.SendCheck | Cmd.Utf8, "once").ToBytes();
    raw.Send(dup, dup.Length, b.LocalEndPoint);
    raw.Send(dup, dup.Length, b.LocalEndPoint);
    var acks = 0;
    while (acks < 2)
    {
        var r = raw.ReceiveAsync();
        if (!await Within(r)) break;
        if (Packet.Parse(r.Result.Buffer) is { Mode: Cmd.RecvMsg, Body: "7" }) acks++;
    }
    Check("plain message from an old app works, repeated one shown once", acks == 2 && inbox.Count(t => t == "once") == 1 && !encrypted[^1]);

    // Eve uses Alice's name from her own address.
    var alice = Crypto.SignedName("alice", keyA);
    void Eve(uint no, uint cmd, string body) { var x = new Packet(no, alice, "PC-A", cmd | Cmd.Utf8, body).ToBytes(); raw.Send(x, x.Length, b.LocalEndPoint); }
    var before = inbox.Count;
    Eve(50, Cmd.SendMsg, "plain text as Alice");
    Eve(51, Cmd.SendMsg | Cmd.Encrypt, Crypto.Seal("Eve's key as Alice", 51, Encoding.UTF8, pubB, keyEve));
    Eve(52, Cmd.AnsPubKey, Crypto.PublicKeyText(keyEve));
    Eve(53, Cmd.SendMsg | Cmd.Encrypt, Crypto.Seal("Eve's key as Alice", 53, Encoding.UTF8, pubB, keyEve));
    Eve(54, Cmd.BrExit, "");
    await Task.Delay(300);
    Check("impostor's messages are not shown", inbox.Count == before && unreadable == 2 && !aLeft.Task.IsCompleted);
    Check("real Alice still works afterwards", await a.SendAsync(bob, "still me") == SendResult.Delivered && inbox[^1] == "still me");

    var keyless = new Peer("silent", "PC-S", "silent", "", (IPEndPoint)raw.Client.LocalEndPoint!, true, true, true);
    while (raw.Available > 0) { IPEndPoint? _f = null; raw.Receive(ref _f); }
    var noKey = await a.SendAsync(keyless, "must not leak");
    var leaked = false;
    while (raw.Available > 0) { IPEndPoint? _f = null; leaked |= Packet.Parse(raw.Receive(ref _f))?.Mode == Cmd.SendMsg; }
    Check("no key: nothing is sent, no fallback to plain text", noKey == SendResult.NoKey && !leaked);
}
// --- Sealed messages and several people
{
    Message? got = null;
    var openedNos = new List<uint>();
    Peer? opener = null;
    void take(Peer _, Message m) => got = m;
    b.MessageReceived += take;
    a.MessageOpened += (who, no) => { opener = who; openedNos.Add(no); };
    var no = a.NextNo();
    var sent = await a.SendAsync(bob, "secret", seal: true, toSeveral: true, no: no);
    for (var i = 0; i < 100 && got is null; i++) await Task.Delay(10); // confirmed just before it is raised
    Check("sealed message is delivered, marked sealed", sent == SendResult.Delivered
        && got is { Sealed: true, ToSeveral: true, Encrypted: true, Text: "secret" } && got.No == no);
    Check("sender is not told before it is opened", openedNos.Count == 0);
    Check("sender is told once it is opened, and confirms", await b.TellOpenedAsync(await bSeesA.Task, no) && openedNos is [var o] && o == no && opener?.Key == bob.Key);
    got = null;
    await a.SendAsync(bob, "normal");
    for (var i = 0; i < 100 && got is null; i++) await Task.Delay(10);
    Check("normal message is not sealed", got is { Sealed: false, ToSeveral: false, Text: "normal" });
    b.MessageReceived -= take;
}

// --- Away
{
    Peer? bobNow = null;
    var auto = new List<(string Text, bool Encrypted)>();
    var toB = new List<string>();
    a.PeerOnline += x => { if (x.Key == bob.Key) bobNow = x; };
    a.AutoReplyReceived += (_, t, e) => auto.Add((t, e));
    void count(Peer _, Message m) => toB.Add(m.Text);
    b.MessageReceived += count;
    // b announces to nobody, so its status is asked for here.
    async Task<Peer?> Status() { bobNow = null; a.Announce(); for (var i = 0; i < 100 && bobNow is null; i++) await Task.Delay(10); return bobNow; }
    b.SetProfile("Bob வணக்கம்", "Accounts", "In a meeting: back at 3");
    Check("name, group and away status arrive", await Status() is { Away: true, Nick: "Bob வணக்கம்", Group: "Accounts" });
    Check("message to someone away is delivered", await a.SendAsync(bob, "are you there") == SendResult.Delivered);
    await a.SendAsync(bob, "second line");
    await Task.Delay(200);
    Check("one automatic reply, encrypted, message still shown", auto is [("In a meeting: back at 3", true)] && toB is ["are you there", "second line"]);
    a.SetProfile("alice", "", "Having lunch");
    await b.SendAsync(await bSeesA.Task, "both away");
    await Task.Delay(300);
    Check("two away people do not answer each other forever", auto.Count == 1);
    a.SetProfile("alice", "", null);
    b.SetProfile("Bob", "", null);
    Check("back to available", await Status() is { Away: false, Nick: "Bob", Group: "" });
    await a.SendAsync(bob, "hello again");
    await Task.Delay(200);
    Check("no automatic reply when available", auto.Count == 1);
    b.MessageReceived -= count;

    // An old app asks why we are away.
    using var asker = new UdpClient(any);
    b.SetProfile("Bob", "", "Gone home");
    var question = new Packet(7, "old", "PC-O", Cmd.GetAwayText).ToBytes();
    asker.Send(question, question.Length, b.LocalEndPoint);
    var said = asker.ReceiveAsync();
    Check("away text is given when asked", await Within(said) && Packet.Parse(said.Result.Buffer) is { Mode: Cmd.SendAwayText, Body: "Gone home" });
    b.SetProfile("Bob", "", null);
}

// --- The icons next to a message: reply, copy and forward
{
    var (shown, hidden) = (false, true);
    var t = new Thread(() =>
    {
        // As in the chat, from a template.
        var template = (System.Windows.DataTemplate)System.Windows.Markup.XamlReader.Parse("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:l="clr-namespace:IPMessenger;assembly=IPMessenger">
                <StackPanel>
                    <StackPanel.Resources><DataTemplate x:Key="P"><Button /></DataTemplate></StackPanel.Resources>
                    <l:OnDemand Part="{StaticResource P}" KeepsPlace="True" Width="100" />
                    <l:OnDemand Part="{StaticResource P}" />
                </StackPanel>
            </DataTemplate>
            """);
        var panel = (System.Windows.Controls.StackPanel)template.LoadContent();
        shown = panel.Children[0].Visibility == System.Windows.Visibility.Visible;
        hidden = panel.Children[1].Visibility == System.Windows.Visibility.Collapsed;
    });
    t.SetApartmentState(ApartmentState.STA);
    t.Start();
    t.Join();
    Check("the place for the icons next to a message is there", shown && hidden);
}

// --- Shortcuts, also for people with a name in another script
{
    var folder = Path.Combine(Path.GetTempPath(), "IPMessenger-ஜெகன்-" + Guid.NewGuid());
    Directory.CreateDirectory(folder);
    var (target, link) = (Path.Combine(folder, "a & b.exe"), Path.Combine(folder, "Link.lnk"));
    File.WriteAllText(target, "");
    Shortcut.Write(link, target, "24999");
    Check("a shortcut opens what it should", Shortcut.Target(link) == target);
    Directory.Delete(folder, true);
}

// --- Profile pictures
{
    var faces = new List<byte[]?>();
    void Got(Peer who, byte[]? data) { if (who.Key == bob.Key) faces.Add(data); }
    async Task<bool> Until(int count) { for (var i = 0; i < 200 && faces.Count < count; i++) await Task.Delay(10); await Task.Delay(100); return faces.Count == count; }
    a.PictureReceived += Got;
    var file = Path.GetTempFileName();
    try
    {
        var noise = new byte[600 * 300 * 3]; // the hardest picture to make small
        new Random(1).NextBytes(noise);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder { Frames = { System.Windows.Media.Imaging.BitmapFrame.Create(
            System.Windows.Media.Imaging.BitmapSource.Create(600, 300, 96, 96, System.Windows.Media.PixelFormats.Bgr24, null, noise, 1800)) } };
        using (var f = File.Create(file)) png.Save(f);
        var opened = Pictures.Open(file);
        var face = Pictures.MakeFace(opened);
        // Red with blue ends. All of it is in the circle at first, and closer there is only red.
        var ends = new byte[400 * 100 * 3];
        for (var i = 0; i < 400 * 100; i++) ends[i * 3 + (i % 400 is < 60 or >= 340 ? 0 : 2)] = 255;
        var wide = System.Windows.Media.Imaging.BitmapSource.Create(400, 100, 96, 96, System.Windows.Media.PixelFormats.Bgr24, null, ends, 1200);
        (int Red, int Blue) At(byte[] jpeg, int x, int y) { var p = new byte[4]; new System.Windows.Media.Imaging.FormatConvertedBitmap((System.Windows.Media.Imaging.BitmapSource)Pictures.Face(jpeg)!, System.Windows.Media.PixelFormats.Bgr32, null, 0).CopyPixels(new System.Windows.Int32Rect(x, y, 1, 1), p, 4, 0); return (p[2], p[0]); }
        Check("the whole picture fits in the circle at first", At(Pictures.MakeFace(wide), 7, 64) is { Blue: > 200, Red: < 60 } && At(Pictures.MakeFace(wide), 64, 64) is { Red: > 200, Blue: < 60 });
        Check("closer, only the middle is left", At(Pictures.MakeFace(wide, 4.2), 7, 64) is { Red: > 200, Blue: < 60 });
        Check("a picture cannot be moved out of the circle", Pictures.Within(wide, 1, new(9, 9)) is { X: < 0.02, Y: < 0.4 } && Pictures.Within(wide, 4.2, new(9, 0)).X is > 1.4 and < 1.6);
        Check("profile picture is made small and square", face.Length <= LanClient.MaxPictureBytes && Pictures.Face(face) is System.Windows.Media.Imaging.BitmapSource { PixelWidth: 128, PixelHeight: 128 });
        b.Picture = face;
        a.Announce();
        Check("profile picture arrives", await Until(1) && faces[0]!.SequenceEqual(face));
        a.Announce();
        await Task.Delay(300);
        Check("same picture is not sent again", faces.Count == 1);
        b.Picture = null;
        a.Announce();
        Check("removed profile picture disappears", await Until(2) && faces[1] is null);
        File.WriteAllText(file, "not a picture");
        var noFace = false;
        try { Pictures.Open(file); } catch (IOException) { noFace = true; }
        Check("bad picture files are refused", noFace && Pictures.Face([1, 2, 3]) is null && Pictures.Face(null) is null);
    }
    finally { File.Delete(file); a.PictureReceived -= Got; }
}

// --- Read and replies
{
    var read = new List<uint>();
    void Got(Peer who, uint no) { if (who.Key == bob.Key) read.Add(no); }
    a.MessageOpened += Got;
    var no = a.NextNo();
    await a.SendAsync(bob, "ordinary", no: no);
    Check("nobody is told an ordinary message was read before it is", read.Count == 0);
    Check("the sender is told once it was read", b.RunsThisApp(await bSeesA.Task) && await b.TellOpenedAsync(await bSeesA.Task, no) && read is [var x] && x == no);
    a.MessageOpened -= Got;

    var first = new ChatLine(false, "Lunch at 1?\nOr 2?", []);
    var answer = new ChatLine(true, ChatLine.Reply("Ravi", first, "At 1"), []);
    Check("a reply carries the message it answers", answer is { Text: "> Ravi: Lunch at 1? Or 2?\nAt 1", Quote: "Ravi: Lunch at 1? Or 2?", Body: "At 1", Summary: "At 1" });
    Check("a reply to a reply quotes only the answer", new ChatLine(false, ChatLine.Reply("Me", answer, "> ok"), []) is { Quote: "Me: At 1", Body: "> ok" });
    Check("a quote from the original is understood", ChatLine.Split(">one\r\n>two\r\nthree") == ("one\ntwo", "three"));
    Check("text that only has a > is no reply", ChatLine.Split("> 5 items") == ("", "> 5 items") && ChatLine.Split("a\n> b") == ("", "a\n> b"));
    Check("a reply repeats a sealed text only once it is opened", new[] { false, true }.All(mine =>
        !ChatLine.Reply("Ravi", new(mine, "secret", []) { Sealed = true }, "ok").Contains("secret")
        && ChatLine.Reply("Ravi", new(mine, "secret", []) { Sealed = true, Opened = "x" }, "ok") == "> Ravi: secret\nok"));
    Check("a sealed answer repeats our sealed text, but never one we have not opened",
        ChatLine.Reply("Me", new(true, "secret", []) { Sealed = true }, "ok", seal: true) == "> Me: secret\nok"
        && !ChatLine.Reply("Ravi", new(false, "secret", []) { Sealed = true }, "ok", seal: true).Contains("secret"));
    FileItem Named(string name, bool folder = false) => new() { Id = 1, Name = name, IsFolder = folder, Incoming = true };
    Check("a file icon has the letters of its kind", Named("a.b.Pdf").Kind == "PDF" && Named("README").Kind == "" && Named("x.verylong").Kind == "" && Named("v1.2", true).Kind == "" && Named(".").Kind == "");
    Check("no hint without a status", new ChatLine(false, "hi", []).Tip is null);
    Check("ticks: waiting one, arrived two, read blue",
        new ChatLine(true, "x", []) { Status = ChatLine.Waiting } is { Ticks: "✓", IsRead: false }
        && new ChatLine(true, "x", []) { Status = "Delivered" } is { Ticks: "✓✓", IsRead: false }
        && new ChatLine(true, "x", []) { Status = "Delivered", Opened = "Read 10:00" } is { Ticks: "✓✓", IsRead: true, Mark: "" });
}

// --- Looks
{
    var day = new DateTime(2026, 12, 30, 22, 3, 0);
    ChatLine At(bool mine, int hours) => new(mine, "x", []) { Time = day.AddHours(hours) };
    ChatLine[] some = [At(true, 0), At(true, 1), At(false, 1), At(false, 2)];
    for (var i = 0; i < some.Length; i++) some[i].Follow(i == 0 ? null : some[i - 1]);
    Check("the tail is on the first message of each side and day", some.Select(l => l.StartsGroup).SequenceEqual([true, false, true, true]) && some.Select(l => l.StartsDay).SequenceEqual([true, false, false, true]));
    Check("time as am and pm", some[0].Clock == "10:03 pm" && some[3].Clock == "12:03 am");
}

// --- Updates
{
    string Answer(string tag, string digest) => $$"""{ "tag_name": "{{tag}}", "assets": [{ "name": "IPMessenger.exe", "digest": {{digest}}, "browser_download_url": "https://example.com/x" }] }""";
    bool Refused(string json) { try { Updates.Read(json, new(1, 0, 3)); return false; } catch (IOException) { return true; } }
    Check("a newer version is found", Updates.Read(Answer("v1.0.10", "\"sha256:ab\""), new(1, 0, 3)) == new Release(new(1, 0, 10), "https://example.com/x", "ab"));
    Check("the same or an older version is not offered", Updates.Read(Answer("v1.0.3", "\"sha256:ab\""), new(1, 0, 3)) is null && Updates.Read(Answer("v1.0.2", "null"), new(1, 0, 3)) is null);
    Check("answers without version, file or checksum are refused", Refused("<html>") && Refused("{}") && Refused(Answer("new", "null")) && Refused(Answer("v2.0.0", "null")) && Refused("""{ "tag_name": "v2.0.0", "assets": [] }"""));

    Check("the About page tells what is new in this version", Updates.WhatsNew is { Items.Length: > 0 } news && news.Version == $"{Updates.Current}");
    using var web = new HttpListener { Prefixes = { "http://localhost:24254/" } };
    web.Start();
    byte[] program = [.. Enumerable.Range(0, 300_000).Select(i => (byte)i)];
    _ = Task.Run(async () => { while (true) { var x = await web.GetContextAsync(); if (x.Request.RawUrl == "/stuck") { x.Response.ContentLength64 = 9999; x.Response.OutputStream.Write(program, 0, 99); x.Response.OutputStream.Flush(); continue; } if (x.Request.RawUrl != "/x") x.Response.StatusCode = 404; else await x.Response.OutputStream.WriteAsync(program); x.Response.Close(); } });
    var to = Path.GetTempFileName();
    async Task<bool> Fetch(string url, string sum)
    {
        try { await Updates.DownloadAsync(new(new(2, 0, 0), url, sum), to, new Progress<int>(), default); return true; }
        catch (IOException) { return false; }
    }
    var right = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(program)).ToLowerInvariant();
    Check("a new version is downloaded whole", await Fetch("http://localhost:24254/x", right) && File.ReadAllBytes(to).SequenceEqual(program));
    Check("a damaged download is refused and removed", !await Fetch("http://localhost:24254/x", "00" + right[2..]) && !File.Exists(to));
    Updates.Patience = TimeSpan.FromSeconds(1);
    Check("a download that stands still is given up", await Within(Fetch("http://localhost:24254/stuck", right), 5000) && !File.Exists(to));
    Check("a failed download is reported", !await Fetch("http://localhost:24254/none", right) && !File.Exists(to));
}

// --- Emoji
{
    string Signs(string text) => string.Join("|", Emoji.Split(text).Where(p => p.Emoji).Select(p => p.Text));
    var said = "Ok 👍🏽, வணக்கம் 👨‍👩‍👧❤️ 1 ✓✓ ⭐ 1️⃣ ❤ (c)😀😀";
    Check("emoji are found, whole", Signs(said) == "👍🏽|👨‍👩‍👧|❤️|⭐|1️⃣|😀|😀");
    Check("text with emoji stays complete", string.Concat(Emoji.Split(said).Select(p => p.Text)) == said && !Emoji.In("வணக்கம் 12:30 ✓ \ud83d"));
    Check("endless emoji stay text", !Emoji.In(string.Join("\u200d", Enumerable.Repeat("👨", 500))));
    bool Colour(string sign)
    {
        if (Emoji.Picture(sign, 28) is not { } p) return false;
        var data = new byte[p.PixelWidth * p.PixelHeight * 4];
        p.CopyPixels(data, p.PixelWidth * 4, 0);
        return data.Chunk(4).Count(x => x.Take(3).Max() - x.Take(3).Min() > 60) > 50;
    }
    Check("emoji are drawn in colour", Colour("😀") && Colour("👨‍👩‍👧") && Colour("❤️"));
}

// --- Marks on pictures
{
    var white = System.Windows.Media.Imaging.BitmapSource.Create(200, 100, 120, 120, System.Windows.Media.PixelFormats.Bgr24, null, Enumerable.Repeat((byte)255, 200 * 100 * 3).ToArray(), 600);
    Func<int, int, bool> Drawn(MarkTool tool, string note = "", params System.Windows.Point[] points)
    {
        var marked = Marks.On(white, [new(tool, System.Windows.Media.Colors.Red, [.. points], note)]);
        return (x, y) => { var p = new byte[4]; marked.CopyPixels(new(x, y, 1, 1), p, 4, 0); return p[2] > 200 && p[1] < 60; };
    }
    var box = Drawn(MarkTool.Box, "", new(120, 70), new(20, 10));
    Check("a box is drawn where it was put", box(70, 10) && box(20, 40) && box(120, 40) && !box(70, 40) && !box(70, 4));
    var pen = Drawn(MarkTool.Pen, "", new(10, 10), new(100, 10), new(100, 90));
    var line = Drawn(MarkTool.Line, "", new(10, 10), new(100, 90));
    Check("a pen follows the mouse, a line is straight", pen(50, 10) && pen(100, 50) && !pen(55, 50) && line(55, 50) && !line(100, 50));
    var arrow = Drawn(MarkTool.Arrow, "", new(20, 50), new(150, 50));
    Check("an arrow points at its start", arrow(32, 54) && arrow(100, 50) && !arrow(100, 54) && !arrow(145, 54));
    var noted = Drawn(MarkTool.Arrow, "Look here, a long note that has to stay inside of the picture", new(20, 80), new(195, 10));
    Check("a note at the edge stays in the picture", Enumerable.Range(0, 40).Any(y => noted(198, y) || noted(197, y) || noted(196, y)));
}

// --- Links
{
    string Found(string text) => string.Join(" ", Links.Split(text).Where(p => p.Link is not null).Select(p => p.Link!.OriginalString));
    var line = "See https://a.example/x?y=1&z=2, or (http://b.example/w_(1)).\nவணக்கம் www.c.example! 'http://d.example:8080/' \"https://e.example\"";
    Check("web links are found, without what surrounds them", Found(line) == "https://a.example/x?y=1&z=2 http://b.example/w_(1) http://www.c.example http://d.example:8080/ https://e.example");
    Check("text with links stays complete", string.Concat(Links.Split(line).Select(p => p.Text)) == line);
    Check("only web addresses become links", !Links.In("file:///c:/x.exe C:\\x.exe \\\\pc\\x.exe javascript:alert(1) http:// https://. www. a.b mailto:a@b.example"));
}

// --- Refresh
{
    var left = new List<Peer>();
    void Gone(Peer x) => left.Add(x);
    b.PeerOffline += Gone;
    using (var ghost = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0))) // loses power without saying goodbye
        ghost.Send(new Packet(1, "ghost", "PC-G", Cmd.BrEntry, "ghost").ToBytes(), b.LocalEndPoint);
    await Task.Delay(200);
    await b.RefreshAsync();
    Check("refresh drops only people who do not answer", left.Any(x => x.User == "ghost") && !left.Any(a.IsMe));
    b.PeerOffline -= Gone;
}

// --- Extra addresses
{
    using var far = new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.2"), b.LocalEndPoint.Port)); // "another office"
    b.Extra = [IPAddress.Parse("127.0.0.2")];
    b.Announce();
    var heard = far.ReceiveAsync();
    Check("extra addresses are announced to", await Within(heard) && Packet.Parse(heard.Result.Buffer) is { Mode: Cmd.BrEntry });
    b.Extra = [];
}

// --- Settings
{
    var s = new Settings { Name = " A\nB\0 ", Group = null!, AwayAfterMinutes = -5, AutoSaveMB = 0, SaveFolder = "relative", Hotkey = "ab", Theme = "Pink", Pinned = null!, ExtraAddresses = ["5", "192.168.5.255", " 192.168.5.255", "x", null!], AwayMessages = ["", " x\r", "x", new string('y', 500)] };
    s.Tidy();
    Check("settings are cleaned before use", s is { Name: "A B", Group: "", AwayAfterMinutes: 0, AutoSaveMB: 1, AutoSave: false, Hotkey: "", Theme: "", Pinned: [], ExtraAddresses: ["192.168.5.255"], AwayMessages: ["x", { Length: 200 }] } && Path.IsPathFullyQualified(s.SaveFolder));
    var mine = History.PathFor(24253).Replace("history", "settings").Replace(".jsonl", ".json");
    var copy = Path.ChangeExtension(mine, ".backup.json");
    try
    {
        var start = Settings.Load(24253); // its own entry, never the one of the real app
        start.StartWithWindows = true;
        var on = start.StartWithWindows;
        start.StartWithWindows = false;
        Check("start with Windows switches on and off", on && !start.StartWithWindows);
        Check("no settings file means standard settings", Settings.Load(24253) is { PopUp: true, AwayMessages.Length: 6 });
        var t = Settings.Load(24253);
        (t.Name, t.PopUp, t.AwayMessages) = ("ஜெகன்", false, ["சாப்பாடு"]);
        t.Pinned = ["ANN\nPC\nANN"];
        t.Save();
        Check("settings survive a restart", Settings.Load(24253) is { Name: "ஜெகன்", PopUp: false, Pinned: ["ANN\nPC\nANN"], AwayMessages: ["சாப்பாடு"] });
        File.WriteAllText(mine, "{ damaged");
        Check("damaged settings file: the copy is used", Settings.Load(24253) is { Name: "ஜெகன்", PopUp: false });
        File.WriteAllText(copy, "{ damaged");
        Check("both damaged: standard settings, and the files are left alone", Settings.Load(24253) is { PopUp: true } && File.ReadAllText(mine) == "{ damaged");
        File.Delete(copy);
        File.WriteAllText(mine, """{ "Name": "Old version", "Group": "Stores", "SomethingOld": 1 }""");
        var before = File.ReadAllText(mine);
        Check("settings of an older version are kept as they are", Settings.Load(24253) is { Name: "Old version", Group: "Stores" } && File.ReadAllText(mine) == before && File.ReadAllText(copy) == before);
        File.Delete(mine); File.Delete(copy);
        Settings.Load(24253);
        Check("the first start saves the settings", File.Exists(mine) && File.Exists(copy));

        const string Root = @"Software\IPMessengerCheck";
        try
        {
            using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Root + @"\IPMsgEng"))
            {
                k.SetValue("NickNameStr", "Meena"); k.SetValue("GroupNameStr", "Stores");
                foreach (var (n, v) in new[] { ("NoBeep", 1), ("NoPopup", 1), ("SecretCheck", 1), ("OpenCheck", 0), ("LogCheck", 0) }) k.SetValue(n, v);
                using var l = k.CreateSubKey("BroadCast"); l.SetValue("0", "192.168.5.255");
            }
            var o = Settings.Original(Root);
            Check("first start takes over the original's settings, but the pop-up is on", o is { Name: "Meena", Group: "Stores", Sound: false, PopUp: true, Seal: true, TellOpened: false, KeepHistory: false, ExtraAddresses: ["192.168.5.255"], AwayMessages.Length: 6 });
            Check("without the original: standard settings", Settings.Original(Root + "None") is { Sound: true, PopUp: true, Seal: false, KeepHistory: true });
        }
        finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(Root, false); }
    }
    finally { File.Delete(mine); File.Delete(copy); }
}

// --- History
var historyDir = Directory.CreateTempSubdirectory("ipmsg-check-").FullName;
try
{
    var path = Path.Combine(historyDir, "new folder", "history.jsonl");
    var history = new History(path);
    Check("no history yet is fine", history.Load().Count == 0);
    HistoryEntry Entry(int minute, string text) => new(new DateTime(2026, 1, 2, 3, minute, 0), "user", "PC", "Nick", true, text, ["a.txt (1 KB)"], "Delivered");
    var tricky = "வணக்கம் 😀 \"quotes\" \\ {}\nsecond line\r\n\u2028end";
    history.Add(Entry(2, tricky));
    history.Add(Entry(1, "earlier, saved later"));
    var back = new History(path).Load();
    Check("history survives a restart, in order", back.Count == 2 && back[0].Text == "earlier, saved later" && back[1].Text == tricky
        && back[1] is { Mine: true, Status: "Delivered", Files: ["a.txt (1 KB)"] } && back[1].Time == Entry(2, "").Time);
    File.AppendAllText(path, "\nnull\n{}\n[1]\n{\"Text\":5}\n\0\0\0\n{\"Time\":\"2026-01-0"); // rubbish, then cut off by a crash
    history.Add(Entry(3, "after the crash"));
    back = history.Load();
    Check("damaged lines are skipped, nothing else is lost", back.Count == 3 && back[2].Text == "after the crash");
    var waiting = Entry(4, "sealed") with { Mine = false, No = 9, Sealed = true };
    history.Add(waiting);
    Check("sealed message stays sealed after a restart", history.Load()[^1] is { Sealed: true, Opened: "", No: 9 });
    history.Add(waiting with { Opened = "Opened 10:00" });
    back = history.Load();
    Check("waiting message keeps its files", Reload(new(DateTime.Now, "u", "h", "n", true, "later", ["a.txt"], "Waiting", 5, ToSend: [@"C:\a.txt"], ToSeveral: true)) is { ToSend: [@"C:\a.txt"], ToSeveral: true, No: 5 });
    HistoryEntry Reload(HistoryEntry e) { var h = new History(path + "3"); h.Add(e); return h.Load()[^1]; }
    Check("opened message is listed once, as opened", back.Count == 4 && back[^1] is { Opened: "Opened 10:00", Text: "sealed" });
    var stars = new History(path + "6");
    void Star(HistoryEntry e, bool on) => stars.Star(e.Time, e.User, e.Host, e.Mine, on);
    var now = new HistoryEntry(DateTime.Now, "user", "PC", "Nick", false, "got now", [], "");
    stars.AddAll([Entry(1, "one"), Entry(2, "two"), Entry(2, "theirs") with { Mine = false }, now, waiting]);
    Star(Entry(1, ""), true); Star(Entry(2, ""), true); Star(now, true); Star(waiting, true); Star(Entry(1, ""), false);
    stars.Add(waiting with { Opened = "Opened 10:00" }); // saved again after the star
    Check("stars survive a restart, the last change counts", stars.Load().Where(e => e.Starred).Select(e => e.Text).SequenceEqual(["two", "sealed", "got now"]) && stars.Load().Count == 5);
    Check("a star is not a message in older versions", File.ReadAllLines(path + "6").Count(l => l.Contains("\"Star\"") && !l.Contains("\"Nick\"")) == 5 && !File.ReadAllText(path + "6").Contains("Starred"));
    HistoryEntry Moved(HistoryEntry e) => e with { User = "new key", Nick = "Me" };
    Check("stars follow a message to its new chat", stars.Load(Moved).Count(e => e is { Starred: true, User: "new key", Nick: "Me" }) == 3);
    HistoryEntry[] some = [Entry(1, "Lunch at ONE") with { Nick = "Priya" }, Entry(2, "lunch tomorrow") with { Nick = "Ravi", Files = ["menu.pdf (1 KB)"] },
        Entry(3, "secret lunch") with { Mine = false, Sealed = true }, Entry(4, "சாப்பாடு")];
    Check("search finds words, files and people, newest first", History.Find(some, "lunch").Select(e => e.Nick).SequenceEqual(["Ravi", "Priya"])
        && History.Find(some, "one priya").Count() == 1 && History.Find(some, "MENU lunch").Count() == 1 && History.Find(some, "சாப்").Count() == 1);
    Check("search does not reveal unopened sealed messages", !History.Find(some, "secret").Any() && History.Find(some, "sealed").Single().Shown == "Sealed message");
    File.WriteAllLines(path + "2", Enumerable.Range(0, 100_000).Select(i => System.Text.Json.JsonSerializer.Serialize(Entry(i % 60, "message " + i))));
    var clock = Stopwatch.StartNew();
    var many = new History(path + "2").Load().Count;
    Console.WriteLine($"     100,000 messages load in {clock.ElapsedMilliseconds} ms");
    Check("long history loads", many == 100_000);
    // The original's own history, if it was ever used on this PC. Only read, and copied to the temporary folder.
    if (File.Exists(OldHistory.DefaultPath))
    {
        var mineNow = new History(path + "4");
        var store = Path.Combine(historyDir, "Pictures");
        var old = OldHistory.Import(OldHistory.DefaultPath, mineNow, store);
        var pics = Directory.Exists(store) ? Directory.GetFiles(store).Length : 0;
        Console.WriteLine($"     {old.Count} old messages, {old.Count(e => e.Mine)} sent, {old.Select(e => e.User + e.Host).Distinct().Count()} people, {old.Sum(e => e.Files.Length)} files, {pics} pictures, {old.FirstOrDefault()?.Time:s} to {old.LastOrDefault()?.Time:s}");
        Check("old messages are copied once", mineNow.Load().Count == old.Count && OldHistory.Import(OldHistory.DefaultPath, mineNow, store).Count == 0 && mineNow.Load().Count == old.Count);
    }
    File.WriteAllText(path + "5", "this is not a database, but long enough to look at");
    var notOld = false;
    try { OldHistory.Read(path + "5"); } catch (IOException) { notOld = true; }
    Check("another kind of file is refused as old history", notOld);
}
finally { Directory.Delete(historyDir, true); }

// --- Files
var root = Directory.CreateTempSubdirectory("ipmsg-check-").FullName;
try
{
    string Dir(string name) => Directory.CreateDirectory(Path.Combine(root, name)).FullName;
    string from = Dir("from"), to = Dir("to");
    async Task<List<FileItem>> Offer(Peer who, params string[] paths)
    {
        offered = (null!, null);
        var id = 1;
        var ok = await a.SendAsync(who, "files", [.. paths.Select(x => FileItem.Offer(id++, x))]);
        for (var i = 0; i < 100 && offered.Files is null; i++) await Task.Delay(10); // confirmed just before it is raised
        return ok == SendResult.Delivered && offered.Files is { } f ? f : [];
    }
    var bigFile = Path.Combine(from, "பெரிய file.bin");
    var bytes = new byte[40_000_003];
    rnd.NextBytes(bytes);
    File.WriteAllBytes(bigFile, bytes);
    File.SetLastWriteTimeUtc(bigFile, new DateTime(2020, 1, 2, 3, 4, 6, DateTimeKind.Utc));
    var tree = Dir(@"from\tree");
    Dir(@"from\tree\empty");
    var deep = Dir(@"from\tree\a\b\c");
    File.WriteAllText(Path.Combine(deep, "note.txt"), "deep");
    File.WriteAllText(Path.Combine(tree, "zero.txt"), "");
    for (var i = 0; i < 200; i++) File.WriteAllText(Path.Combine(tree, $"f{i}.txt"), new string('x', i));
    string List(string d) => string.Join("|", Directory.EnumerateFileSystemEntries(d, "*", SearchOption.AllDirectories).Order()
        .Select(x => Path.GetRelativePath(d, x) + (File.Exists(x) ? ":" + Convert.ToHexString(SHA1.HashData(File.ReadAllBytes(x))) : "")));

    var got = await Offer(bob, bigFile, tree);
    Check("file list arrives", got is [{ IsFolder: false, Encrypted: true, Size: 40_000_003 }, { IsFolder: true }]);
    var clock = Stopwatch.StartNew();
    await Task.WhenAll(got.Select(f => b.DownloadAsync(offered.From, f, to))); // both at the same time
    var saved = Path.Combine(to, "பெரிய file.bin");
    Check("large file is identical", got[0].State == FileState.Done && File.ReadAllBytes(saved).AsSpan().SequenceEqual(bytes)
                                     && File.GetLastWriteTimeUtc(saved) == File.GetLastWriteTimeUtc(bigFile));
    Console.WriteLine($"     40 MB in {clock.ElapsedMilliseconds} ms");
    Check("folder is identical", got[1].State == FileState.Done && List(Path.Combine(to, "tree")) == List(tree));

    await b.DownloadAsync(offered.From, FileItem.ParseOffer(FileItem.ToOffer([FileItem.Offer(1, bigFile)]), got[0].PacketNo, true)[0], to);
    Check("a saved file cannot be fetched again", Directory.GetFiles(to).Length == 1);

    var same = Path.Combine(Dir(@"from\other"), Path.GetFileName(bigFile));
    File.WriteAllText(same, "second");
    got = await Offer(bob, bigFile, same);
    await Task.WhenAll(got.Select(f => b.DownloadAsync(offered.From, f, to)));
    Check("same names never overwrite each other", got.All(f => f.State == FileState.Done) && got.Select(f => f.Path).Append(saved).Distinct().Count() == 3
        && File.ReadAllText(got[1].Path) == "second" && File.ReadAllBytes(saved).Length == bytes.Length);

    got = await Offer(bob, bigFile);
    var before = Directory.GetFiles(to).Length;
    var download = b.DownloadAsync(offered.From, got[0], to);
    got[0].Cancel();
    await download;
    Check("cancelled download leaves nothing behind", got[0].State == FileState.Failed && Directory.GetFiles(to).Length == before);
    await Task.Delay(300);
    await b.DownloadAsync(offered.From, got[0], to);
    Check("and can be tried again", got[0].State == FileState.Done);

    // The announced size is what counts when nobody is asked.
    var growing = Path.Combine(from, "growing.txt");
    File.WriteAllText(growing, "small");
    got = await Offer(bob, growing);
    File.WriteAllText(growing, new string('x', 5000));
    var files = Directory.GetFiles(to).Length;
    await b.DownloadAsync(offered.From, got[0], to, most: got[0].Size);
    Check("file larger than announced is refused", got[0].State == FileState.Failed && Directory.GetFiles(to).Length == files);

    // Pictures inside a message
    var pixels = new byte[300 * 200 * 4];
    rnd.NextBytes(pixels);
    var shot = System.Windows.Media.Imaging.BitmapSource.Create(300, 200, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, pixels, 1200);
    shot.Freeze(); // used from several threads here
    var png = Pictures.Save(Dir("pictures"), shot);
    await Task.Delay(50);
    a.Announce();
    await Task.Delay(200);
    offered = (null!, null);
    await a.SendAsync(bob with { TakesPictures = true }, "look", [FileItem.Offer(1, png, picture: true), FileItem.Offer(2, same)]);
    for (var i = 0; i < 100 && offered.Files is null; i++) await Task.Delay(10);
    got = offered.Files ?? [];
    Check("picture arrives as a picture, file as a file", got is [{ Picture: true, FitsInText: true, Encrypted: true }, { Picture: false }]);
    await b.DownloadAsync(offered.From, got[0], to);
    Check("picture is identical and can be shown", got[0].State == FileState.Done && File.ReadAllBytes(got[0].Path).AsSpan().SequenceEqual(File.ReadAllBytes(png)) && got[0].HasImage);
    Check("an app without pictures gets it as a file", FileItem.ParseOffer(FileItem.ToOffer([FileItem.Offer(1, png, picture: true)]), 1, true) is [{ Picture: false }]);
    var bad = Path.Combine(root, "bad.png");
    File.WriteAllText(bad, "not a picture");
    var giant = File.ReadAllBytes(png);
    new byte[] { 0, 1, 0, 0, 0, 1, 0, 0 }.CopyTo(giant, 16); // claims 65536 x 65536
    var crc = Crc(giant.AsSpan(12, 17));
    crc.CopyTo(giant, 29);
    File.WriteAllBytes(bad + "2", giant);
    Check("damaged and gigantic pictures are not shown", Pictures.Load(bad) is null && Pictures.Load(bad + "2") is null && Pictures.Load(bad + "3") is null);
    var copied = new System.Windows.DataObject();
    copied.SetData("PNG", new MemoryStream(File.ReadAllBytes(png)));
    Check("copied PNG is picked up", Pictures.From(copied) is { PixelWidth: 300 });
    copied = new System.Windows.DataObject();
    copied.SetData(System.Windows.DataFormats.Bitmap, shot);
    Check("copied bitmap is picked up, text alone is not", Pictures.From(copied) is { PixelWidth: 300 } && Pictures.From(new System.Windows.DataObject("just text")) is null);

    // Eve asks for Bob's file: without encryption, with her own key, and from the right address but another name.
    got = await Offer(bob, same);
    async Task<int> Steal(Packet request)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(a.LocalEndPoint);
        await tcp.GetStream().WriteAsync(request.ToBytes());
        var read = tcp.GetStream().ReadAsync(new byte[100]).AsTask();
        try { return await Within(read) ? await read : 0; } catch (IOException) { return 0; }
    }
    var ask = $"{got[0].PacketNo:x}:{got[0].Id:x}:0:";
    var askSealed = Crypto.Seal(ask, 60, Encoding.UTF8, pubA, keyEve);
    var stolen = 0;
    foreach (var x in new[] { ("பாப்", Cmd.GetFile, ask), ("பாப்", Cmd.GetFile | Cmd.Encrypt, askSealed), ("eve", Cmd.GetFile, ask), ("eve", Cmd.GetFolder, ask) })
        stolen += await Steal(new Packet(60, x.Item1 == "eve" ? "eve" : Crypto.SignedName(x.Item1, keyB), "PC-B", x.Item2 | Cmd.Utf8, x.Item3));
    Check("nobody else can fetch the file", stolen == 0);

    // A hostile sender: its folder tries to escape, uses device names and hidden text direction.
    using var evil = new MemoryStream();
    void Entry(string name, string content, int type)
    {
        var h = Encoding.UTF8.GetBytes($"0000:{name}:{content.Length:x}:{type}:");
        Encoding.ASCII.GetBytes(h.Length.ToString("x4"), h);
        evil.Write(h); evil.Write(Encoding.UTF8.GetBytes(content));
    }
    Entry("x", "", 2);
    foreach (var n in new[] { @"..\..\escape1.txt", "../escape2.txt", @"C::\escape3.txt", "NUL", "con.txt", "a.txt::stream", "a\u202Egpj.exe", "..", "" }) Entry(n, "bad", 1);
    Entry("..", "", 2); Entry("inside.txt", "ok", 1); Entry(".", "", 3); Entry(".", "", 3);
    evil.Position = 0;
    var trap = Dir("trap");
    var box = FileWire.Reserve(Dir(@"trap\box"), "safe", folder: true);
    using (var wire = new FileWire(evil, default)) await wire.ReceiveTreeAsync(box, true, Encoding.UTF8, _ => { });
    var all = Directory.GetFiles(root, "*", SearchOption.AllDirectories).Where(f => File.ReadAllText(f) is "bad" or "ok").ToList();
    Check("hostile names stay inside the chosen folder", all.Count == 10 && all.All(f => f.StartsWith(box + @"\")) && all.All(f => !f.Contains('\u202E')));

    // An old app without encryption asks the old way.
    using var oldApp = new UdpClient(any);
    var oldPeer = new Peer("old", "PC-O", "old", "", (IPEndPoint)oldApp.Client.LocalEndPoint!, false, false, true);
    var sending = a.SendAsync(oldPeer, "take this", [FileItem.Offer(5, same)]);
    var msg = Packet.Parse((await oldApp.ReceiveAsync()).Buffer)!;
    var ackBytes = new Packet(1, "old", "PC-O", Cmd.RecvMsg, msg.No.ToString()).ToBytes();
    oldApp.Send(ackBytes, ackBytes.Length, a.LocalEndPoint);
    await sending;
    using (var tcp = new TcpClient())
    {
        await tcp.ConnectAsync(a.LocalEndPoint);
        await tcp.GetStream().WriteAsync(new Packet(2, "old", "PC-O", Cmd.GetFile, $"{msg.No:x}:5:0:").ToBytes());
        using var reader = new StreamReader(tcp.GetStream());
        Check("old app without encryption gets its file", msg.Has(Cmd.FileAttach) && msg.Ext.StartsWith("5:") && await reader.ReadToEndAsync() == "second");
    }
}
finally { Directory.Delete(root, true); }

// --- One person, two apps
{
    Peer P(string user, string host, string nick) => new(user, host, nick, "", any, true, true, true);
    var before = P("u5-<8aba9573454aa811>", "PC-G", "Gautham");
    Check("the original and this app are the same person", before.Person == P("U5-<af65029dfe0242d9>", "pc-g", "gautham").Person);
    Check("a PC with a new owner is another person", before.Person != P("u5-<af65029dfe0242d9>", "PC-G", "Naveen").Person && before.Person != P("u5-<af65029dfe0242d9>", "PC-H", "Gautham").Person);

    HistoryEntry E(string user, string nick) => new(DateTime.Now, user, "PC-G", nick, false, "x", [], "");
    var persons = History.People([E("u5-<8aba9573454aa811>", "Old name"), E("u5-<8aba9573454aa811>", "Gautham"), E("u5-<af65029dfe0242d9>", "Gautham"), E("u5-<1111111111111111>", "Naveen")]);
    Check("the history joins them by their last name", persons.Count == 3 && persons.Values.Distinct().Count() == 2);

    // A new message brings the chat to the top of the list.
    var chat = new Conversation(before with { Group = "Stores" }, true);
    Conversation.ByGroup = false;
    var own = chat.Section;
    chat.Add(new ChatLine(false, "hello", []));
    chat.AddUnread();
    var onTop = chat.Section;
    chat.MarkRead();
    Conversation.ByGroup = true;
    chat.IsPinned = true;
    Check("under groups, everyone stays in their own group", chat is { IsNew: true, IsPinned: true, Section: "Stores", GroupPlace: 1 });
    chat.IsPinned = false;
    Check("a new message lists the person on top until the chat is closed", own == "Recent" && onTop == Conversation.NewSection && chat.IsNew && chat.Latest > DateTime.Now.AddMinutes(-1));

    var other = chat.Title;
    Conversation.OwnKey = before.Key;
    var note = FileItem.Offer(1, Environment.ProcessPath!).ForMyself();
    Check("the chat with ourselves says so, and its files need no saving", other == "Gautham" && chat is { Title: "Gautham (You)", Info: "Message yourself" }
        && note is { State: FileState.Done, Action: "Show in folder" });
    Conversation.OwnKey = "";

    ChatLine M(string status, bool partly = false, params FileItem[] files) => new(true, "x", files) { Status = status, Partly = partly };
    var mineToSend = FileItem.Offer(2, Environment.ProcessPath!);
    Check("only a message that was not sent, and is whole, can be sent again", M("Not sent: cancelled", false, mineToSend).CanSendAgain && !M("Not sent: x", true).CanSendAgain
        && !M("Not sent: x", false, note).CanSendAgain && !M("Delivered").CanSendAgain && !M(ChatLine.Waiting).CanSendAgain);
    mineToSend.Fail("");
    mineToSend.OfferAgain();
    Check("its file is offered again", mineToSend is { State: FileState.Waiting, Error: "" });

    // Another app takes over the same address and port.
    using var one = new LanClient("eve", "PC-E", keyA, any, []);
    _ = one.RunAsync();
    List<string> came = [], left = [];
    one.PeerOnline += x => came.Add(x.Nick);
    one.PeerOffline += x => left.Add(x.Nick);
    using var wire = new UdpClient(any);
    foreach (var name in new[] { "first", "second" })
    {
        var hello = new Packet(1, name, "PC-W", Cmd.BrEntry, name).ToBytes();
        wire.Send(hello, hello.Length, one.LocalEndPoint);
        await Task.Delay(200);
    }
    Check("a new app at the same address replaces the one before", came.SequenceEqual(["first", "second"]) && left.SequenceEqual(["first"]));
    using var next = new LanClient("fay", "PC-F", keyB, any, [], home: 24255);
    Check("beside the original only on another port", next.Beside && !one.Beside);
}

a.Dispose();
Check("leaving is noticed", await Within(aLeft.Task));
b.Dispose();
var c = new LanClient("dave", "PC-D", keyA, any, []);
_ = c.RunAsync();
Check("message to a closed app reports failure", await c.SendAsync(bob with { Encrypts = false }, "anyone?") == SendResult.NoReply);
c.Dispose();

{
    // As in a window: what comes next waits for its turn, and the user closes the app before that.
    var turn = new Later();
    var before = SynchronizationContext.Current;
    var closing = new LanClient("gil", "PC-G", keyA, any, []);
    var at = closing.LocalEndPoint;
    SynchronizationContext.SetSynchronizationContext(turn);
    var run = closing.RunAsync();
    SynchronizationContext.SetSynchronizationContext(before);
    using var wire = new UdpClient(any);
    var hello = new Packet(1, "late", "PC-L", Cmd.BrEntry, "late").ToBytes();
    wire.Send(hello, hello.Length, at);
    var waiting = SpinWait.SpinUntil(() => !turn.Work.IsEmpty, 3000);
    closing.Dispose();
    while (turn.Work.TryDequeue(out var w)) w();
    Check("closing while a message waits is not an error", waiting && run.IsCompletedSuccessfully);
}

// --- Original IPMsg
if (args.Contains("real"))
{
    const int port = 24251;
    var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IPMsg");
    async Task<string> IpCmd(params string[] a)
    {
        using var x = Process.Start(new ProcessStartInfo(Path.Combine(dir, "ipcmd.exe"), [$"/port={port}", "/nic=127.0.0.1", .. a])
            { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var text = x.StandardOutput.ReadToEndAsync();
        if (!await Within(x.WaitForExitAsync(), 8000)) { x.Kill(); return "ipcmd did not finish"; }
        return $"exit {x.ExitCode}: {(await text).Trim()}";
    }
    using var original = Process.Start(Path.Combine(dir, "IPMsg.exe"), [$"{port}", "/NIC", "127.0.0.1"]);
    try
    {
        using var me = new LanClient("ipmsg-check", "CHECK", keyA, any, [new(IPAddress.Loopback, port)]);
        TaskCompletionSource<Peer> found = new();
        TaskCompletionSource<(string Text, bool Encrypted)> answer = new();
        me.PeerOnline += x => found.TrySetResult(x);
        List<FileItem> realFiles = [];
        Message? lastReal = null;
        me.MessageReceived += (_, m) => { lastReal = m; realFiles = m.Files; answer.TrySetResult((m.Text, m.Encrypted)); };
        me.MessageUnreadable += _ => Console.WriteLine("     could not open a message from the original");
        _ = me.RunAsync();
        for (var i = 0; i < 15 && !found.Task.IsCompleted; i++) { me.Announce(); await Within(found.Task, 700); }
        Check("original IPMsg answers our entry", found.Task.IsCompleted);
        if (found.Task.IsCompleted)
        {
            var real = await found.Task;
            Check("original offers encryption and a signed name", real.Encrypts && Crypto.HasFingerprint(real.User));
            Check("original confirms our encrypted message",
                await me.SendAsync(real, "Encrypted test from your own IP Messenger. வணக்கம் 👍\nYou can close this.") == SendResult.Delivered);
            Console.WriteLine("     ipcmd send: " + await IpCmd("send", "/noseal", Crypto.SignedName("ipmsg-check", keyA), "reply: வணக்கம்"));
            await Within(answer.Task, 6000);
            Check("we decrypt the original's message", answer.Task.IsCompleted && answer.Task.Result is { Encrypted: true } m && m.Text.StartsWith("reply:"));
            if (answer.Task.IsCompleted) Console.WriteLine($"     got: {answer.Task.Result}");

            // Sealed
            Console.WriteLine("     ipcmd send sealed: " + await IpCmd("send", Crypto.SignedName("ipmsg-check", keyA), "sealed one"));
            for (var i = 0; i < 30 && lastReal is not { Sealed: true }; i++) await Task.Delay(100);
            Check("the original's sealed message arrives sealed", lastReal is { Sealed: true, Encrypted: true, Text: "sealed one" });
            Check("the original confirms our opened notice", lastReal is not null && await me.TellOpenedAsync(real, lastReal.No));

            // Away, both ways
            Peer? now = null;
            var autoReply = new TaskCompletionSource<(string Text, bool Encrypted)>();
            me.PeerOnline += x => now = x;
            me.AutoReplyReceived += (_, t, e) => autoReply.TrySetResult((t, e));
            Console.WriteLine("     ipcmd setabs 1: " + await IpCmd("setabs", "1"));
            for (var i = 0; i < 20 && now is not { Away: true }; i++) { me.Announce(); await Task.Delay(100); } // its broadcast cannot reach this port
            Check("we see the original go away", now is { Away: true });
            await me.SendAsync(real, "are you away?");
            await Within(autoReply.Task);
            Check("we get the original's automatic reply", autoReply.Task.IsCompleted);
            if (autoReply.Task.IsCompleted) Console.WriteLine($"     got: {autoReply.Task.Result}");
            Console.WriteLine("     ipcmd setabs 0: " + await IpCmd("setabs", "0"));
            for (var i = 0; i < 20 && now is not { Away: false }; i++) { me.Announce(); await Task.Delay(100); } // its broadcast cannot reach this port
            Check("we see the original come back", now is { Away: false });
            var marker = $"In a meeting {Guid.NewGuid():N}";
            me.SetProfile("Check வணக்கம்", "Accounts", marker);
            await Task.Delay(300);
            Console.WriteLine("     ipcmd list: " + (await IpCmd("list")).ReplaceLineEndings(" | "));
            await IpCmd("send", "/noseal", Crypto.SignedName("ipmsg-check", keyA), "are you there?");
            var log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "IPMsg", "ipmsg.log");
            var shown = false;
            for (var i = 0; i < 20 && !shown; i++)
            {
                await Task.Delay(200);
                using var f = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                f.Seek(-Math.Min(f.Length, 20_000), SeekOrigin.End);
                shown = new StreamReader(f).ReadToEnd().Contains(marker);
            }
            Check("the original opens our encrypted automatic reply", shown);
            me.SetProfile("ipmsg-check", "", null);

            var work = Directory.CreateTempSubdirectory("ipmsg-check-").FullName;
            try
            {
                var file = Path.Combine(work, "real வணக்கம்.bin");
                var content = new byte[3_000_001];
                rnd.NextBytes(content);
                File.WriteAllBytes(file, content);
                var folder = Directory.CreateDirectory(Path.Combine(work, "folder", "sub", "deeper")).Parent!.Parent!.FullName;
                File.WriteAllText(Path.Combine(folder, "sub", "deeper", "x.txt"), "deep");
                File.WriteAllText(Path.Combine(folder, "top.txt"), "top");
                var dots = new byte[160 * 90 * 4];
                rnd.NextBytes(dots);
                var picture = FileItem.Offer(1, Pictures.Save(work, System.Windows.Media.Imaging.BitmapSource.Create(160, 90, 96, 96,
                    System.Windows.Media.PixelFormats.Bgr32, null, dots, 640)), picture: true);
                Check("original takes pictures and confirms the message", real.TakesPictures && await me.SendAsync(real, "Test picture:", [picture]) == SendResult.Delivered);
                for (var i = 0; i < 50 && picture.State != FileState.Done; i++) await Task.Delay(100);
                Console.WriteLine($"     picture: {picture.State} {picture.Error} encrypted={picture.Encrypted}");
                var kept = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "IPMsg", "ipmsg_img");
                await Task.Delay(500);
                Check("original fetched the picture and kept it unchanged", picture.State == FileState.Done && Directory.EnumerateFiles(kept, "*.png", SearchOption.AllDirectories)
                    .Any(f => new FileInfo(f).Length == picture.Size && File.ReadAllBytes(f).AsSpan().SequenceEqual(File.ReadAllBytes(picture.Path))));
                answer = new();
                Console.WriteLine("     ipcmd send files: " + await IpCmd("send", $"/file={file}", $"/file={folder}", "/noseal", Crypto.SignedName("ipmsg-check", keyA), "with files"));
                await Within(answer.Task, 6000);
                var target = Directory.CreateDirectory(Path.Combine(work, "saved")).FullName;
                foreach (var f in realFiles) await me.DownloadAsync(real, f, target);
                foreach (var f in realFiles) Console.WriteLine($"     {f.Label}: {f.State} {f.Error}");
                Check("we save the original's file and folder, encrypted", realFiles.Count == 2 && realFiles.All(f => f is { State: FileState.Done, Encrypted: true })
                    && File.ReadAllBytes(Path.Combine(target, Path.GetFileName(file))).AsSpan().SequenceEqual(content)
                    && File.ReadAllText(Path.Combine(target, @"folder\sub\deeper\x.txt")) == "deep" && File.ReadAllText(Path.Combine(target, @"folder\top.txt")) == "top");
            }
            finally { Directory.Delete(work, true); }
        }
    }
    finally
    {
        Console.WriteLine("     ipcmd terminate: " + await IpCmd("terminate"));
        if (!await Within(original.WaitForExitAsync(), 5000)) original.Kill();
    }
}
Console.WriteLine(failed == 0 ? "All checks passed" : $"{failed} failed");
return failed;

class Later : SynchronizationContext
{
    public readonly System.Collections.Concurrent.ConcurrentQueue<Action> Work = new();
    public override void Post(SendOrPostCallback d, object? state) => Work.Enqueue(() => d(state));
}
