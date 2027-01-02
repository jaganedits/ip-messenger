using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace IPMessenger;

/// <summary>A newer version on GitHub. The checksum comes from there too.</summary>
/// <param name="News">What is new in it. Null if that is not known.</param>
public record Release(Version Version, string Url, string Sha256, string[]? News = null);

/// <summary>
/// Finds and installs new versions. The running file is never touched: the new one is saved next to it, started,
/// waits until this app has closed, copies itself over the old file and starts that.
/// </summary>
public static class Updates
{
    const string Latest = "https://api.github.com/repos/jaganedits/ip-messenger/releases/latest";
    /// <summary>Tells a new version to wait until the one before has closed.</summary>
    public const string AfterUpdate = "updated";

    static readonly HttpClient web = new() { DefaultRequestHeaders = { { "User-Agent", "IPMessenger" } } };

    public static Version Current { get; } = typeof(Updates).Assembly.GetName().Version is { } v ? new(v.Major, v.Minor, v.Build) : new(0, 0, 0);
    /// <summary>Found earlier, not installed yet.</summary>
    public static Release? Found { get; set; }

    static string Target => Environment.ProcessPath!;
    static string Downloaded => Path.ChangeExtension(Target, ".new.exe");

    /// <summary>Null if there is nothing newer.</summary>
    /// <exception cref="IOException">GitHub cannot be reached or gave an unusable answer.</exception>
    public static async Task<Release?> FindAsync()
    {
        try
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            return Found = Read(await web.GetStringAsync(Latest, stop.Token), Current);
        }
        catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            throw new IOException("GitHub gets too many questions from this network. Try again in an hour.", e); // 60 an hour for the whole office
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { throw new IOException("GitHub cannot be reached. Check the internet connection.", e); }
    }

    /// <summary>For the About page, the newest first. Each release adds its own, and old ones can go.</summary>
    public static News[] WhatsNew { get; } =
    [
        new("2.2.3",
            "One arrow next to a message opens a menu: reply, copy or forward. A right-click opens the same menu.",
            "What happened to a message, such as when it was read, shows at its time and no longer covers the text."),
        new("2.2.2",
            "Reply, copy and forward are back next to a message while you point at it. They were missing since version 2.1.0.",
            "Right-click a message to reply, copy or forward it."),
        new("2.2.1",
            "Installing is one click: the first window has only the Install button.",
            "The Network page of the settings is easier to understand. The addresses of other offices are under Advanced.",
            "Uninstalling also works while the app is still starting."),
        new("2.2.0",
            "The app can install itself, with an icon in the Start menu and on the desktop. Windows lists it under Installed apps, where you can uninstall it.",
            "Settings save by themselves on every page.",
            "A message that was not sent is marked in red and has a button to send it again.",
            "Groups: everyone stays in their own group, with new messages first.",
            "The History window and the reply box of the pop-up look like the rest of the app."),
        new("2.1.1",
            "Your picture: all of it is in the circle at first. Drag it, or go closer, to choose what others see.",
            "A saved file only says that it is saved. Hold the mouse on its name to see where.",
            "The About page has no Save button. Its switch saves by itself.",
            "No more black border around the list of people. A blue line shows where the keyboard is."),
        new("2.1.0",
            "New messages: the button on the taskbar blinks and shows how many there are. The icon near the clock blinks too.",
            "Emoji have colour while you type.",
            "Files have an icon with their type, and an × to remove one before you send.",
            "Replies show the name and the message they answer beside a blue line.",
            "While the lock is on, the box says that your message will be sealed.",
            "A new version shows here with what is new and how far the download is.",
            "Faster: opening chats, scrolling, searching and changing between chats and groups."),
        new("2.0.0",
            "New settings: pages on the left, options grouped together, and switches instead of check boxes.",
            "Your picture, name and group are on their own page, Profile.",
            "Check for updates is now on this page.",
            "A thin scroll bar that shows only while the mouse is over the list, the chat or the page."),
        new("1.0.14",
            "A new look, in light and dark: calmer colours, rounder messages and clearer icons.",
            "Write to yourself: click your own name in the list. Each message is there once, like notes.",
            "The settings icon now shows two sliders. It is still at the bottom left.",
            "The app's icon shows in Chrome's list of downloads."),
        new("1.0.13",
            "This list: the About page shows what is new in each version."),
        new("1.0.12",
            "The pop-up shows the person's picture and name, with a box to reply.",
            "Forward a message, a picture or a file: point at it and click the envelope with the arrow.",
            "Pin people to the top of the list, with the pin at the top right of their chat.",
            "If the original IP Messenger is open too, the app offers to close it, so nobody sees you twice."),
        new("1.0.11",
            "Copy a message with one click, in the chat and in the pop-up.",
            "A reply to a sealed message shows its text once it was opened.",
            "Questions and error messages have the app's own look."),
        new("1.0.10",
            "Choose light or dark in the settings.",
            "Copy a screenshot, or a picture in the chat, to paste it in another app.")
    ];
    public record News(string Version, params string[] Items);

    /// <summary>GitHub's answer about the newest release.</summary>
    public static Release? Read(string json, Version current)
    {
        try
        {
            var r = JsonDocument.Parse(json).RootElement;
            if (!Version.TryParse(r.GetProperty("tag_name").GetString()?.TrimStart('v'), out var version)) throw new IOException("The answer from GitHub has no version.");
            if (version <= current) return null;
            var file = r.GetProperty("assets").EnumerateArray().First(a => a.GetProperty("name").GetString() == "IPMessenger.exe");
            return file.GetProperty("digest").GetString() is ['s', 'h', 'a', '2', '5', '6', ':', .. var sum]
                ? new(version, file.GetProperty("browser_download_url").GetString()!, sum, NewsIn(r.TryGetProperty("body", out var text) ? text.GetString() : null))
                : throw new IOException("The new version cannot be verified.");
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { throw new IOException("The answer from GitHub cannot be used.", e); }
    }

    /// <summary>The list under the first heading of the release, as plain text.</summary>
    static string[]? NewsIn(string? text)
    {
        var lines = (text ?? "").ReplaceLineEndings("\n").Split('\n').SkipWhile(l => !l.StartsWith("## New")).Skip(1).TakeWhile(l => !l.StartsWith('#'))
            .Where(l => l.StartsWith("- ")).Select(l => l[2..].Replace("**", "").Replace("`", "").Trim()).Take(8).ToArray();
        return lines.Length == 0 ? null : lines;
    }

    /// <summary>How long a download may stand still.</summary>
    public static TimeSpan Patience { get; set; } = TimeSpan.FromSeconds(30);

    public static Task DownloadAsync(Release r, IProgress<int> percent, CancellationToken stop) => DownloadAsync(r, Downloaded, percent, stop);

    /// <exception cref="IOException">Nothing is left behind.</exception>
    public static async Task DownloadAsync(Release r, string to, IProgress<int> percent, CancellationToken stop)
    {
        try
        {
            using var still = CancellationTokenSource.CreateLinkedTokenSource(stop);
            still.CancelAfter(Patience);
            using var answer = await web.GetAsync(r.Url, HttpCompletionOption.ResponseHeadersRead, still.Token);
            answer.EnsureSuccessStatusCode();
            var size = answer.Content.Headers.ContentLength ?? 0;
            using var sum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var from = await answer.Content.ReadAsStreamAsync(still.Token))
            await using (var file = File.Create(to))
            {
                var part = new byte[1 << 17];
                for (int n; (n = await from.ReadAsync(part, still.Token)) > 0;)
                {
                    still.CancelAfter(Patience);
                    sum.AppendData(part, 0, n);
                    await file.WriteAsync(part.AsMemory(0, n), stop);
                    if (size > 0) percent.Report((int)(file.Length * 100 / size));
                }
            }
            if (!Convert.ToHexString(sum.GetHashAndReset()).Equals(r.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The download was damaged. Try again.");
        }
        catch (Exception e)
        {
            Remove(to);
            if (e is HttpRequestException || e is OperationCanceledException && !stop.IsCancellationRequested) throw new IOException("The download stopped. Check the internet connection and try again.", e);
            if (e is UnauthorizedAccessException) throw new IOException($"The new version cannot be saved in {Path.GetDirectoryName(to)}.", e);
            throw;
        }
    }

    /// <summary>To call just before this app closes.</summary>
    public static void StartDownloaded(int port) => Process.Start(Downloaded, [$"{port}", AfterUpdate]);

    /// <summary>For the new version, when it cannot take its place, so that nobody is left without the app.</summary>
    public static void StartOld(int port)
    {
        try { Process.Start(Place, [$"{port}", AfterUpdate]); }
        catch (System.ComponentModel.Win32Exception) { }
    }

    /// <summary>True for a new version that is not in its place yet.</summary>
    public static bool IsDownloaded => Target.EndsWith(".new.exe", StringComparison.OrdinalIgnoreCase);

    static string Place => Target[..^".new.exe".Length] + ".exe";

    /// <summary>Takes the place of the old version, which has closed, and starts from there.</summary>
    public static void TakePlace(int port)
    {
        var place = Place;
        var copy = place + ".tmp"; // so there is always a whole file, even if the power fails now
        File.Copy(Target, copy, overwrite: true);
        for (var tries = 40; ; tries--)
            try { File.Move(copy, place, overwrite: true); break; }
            catch (Exception e) when (tries > 0 && (e is IOException or UnauthorizedAccessException)) { Thread.Sleep(250); } // Windows lets go of it a little later
        Process.Start(place, [$"{port}", AfterUpdate]);
    }

    public static async void CleanUp()
    {
        for (var i = 0; i < 5 && File.Exists(Downloaded); i++)
        {
            Remove(Downloaded);
            await Task.Delay(2000);
        }
    }

    static void Remove(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
