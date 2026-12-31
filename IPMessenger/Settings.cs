using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace IPMessenger;

/// <summary>The user's choices, kept in a small file next to the message history.</summary>
public class Settings
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public string Name { get; set; } = Environment.UserName;
    public string Group { get; set; } = "";
    /// <summary>Profile picture, from <see cref="Pictures.MakeFace"/>.</summary>
    public byte[]? Picture { get; set; }
    /// <summary>"Light", "Dark", or empty to do as Windows does.</summary>
    public string Theme { get; set; } = "";
    public bool PopUp { get; set; } = true;
    public bool Sound { get; set; } = true;
    /// <summary>A .wav file, or empty for the Windows sound.</summary>
    public string SoundFile { get; set; } = "";
    public bool HideText { get; set; }
    public bool Seal { get; set; }
    public bool TellOpened { get; set; } = true;
    public bool ByGroup { get; set; } = true;
    public bool ListOffline { get; set; }
    /// <summary>People kept at the top, by <see cref="Peer.Person"/>.</summary>
    public string[] Pinned { get; set; } = [];
    public bool ShowAddress { get; set; }
    public bool KeepHistory { get; set; } = true;
    /// <summary>Look for a new version once a day.</summary>
    public bool CheckUpdates { get; set; } = true;
    public bool AwayWhenLocked { get; set; }
    /// <summary>Ctrl+Alt+this letter opens the window. Empty = no hotkey.</summary>
    public string Hotkey { get; set; } = "";
    /// <summary>IPv4 addresses outside this network to look for people.</summary>
    public string[] ExtraAddresses { get; set; } = [];

    /// <summary>Minutes without mouse or keyboard before the status becomes Away. 0 = never.</summary>
    public int AwayAfterMinutes { get; set; }
    public string[] AwayMessages { get; set; } =
        ["Away from my desk", "In a meeting", "Having lunch", "With a visitor", "Out of the office", "Gone home"];

    /// <summary>Save received files without asking, up to this many MB per message.</summary>
    public bool AutoSave { get; set; }
    public int AutoSaveMB { get; set; } = 100;
    public string SaveFolder { get; set; } = Downloads;
    static string Downloads => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    /// <summary>Leave the port to the original IP Messenger, so that both can run.</summary>
    public bool Beside { get; set; }

    /// <summary>The user opens the app without installing it, and is not asked again.</summary>
    public bool NoInstall { get; set; }

    [JsonIgnore] public int Port { get; private set; } = LanClient.DefaultPort;

    static string PathFor(int port) => Path.ChangeExtension(History.PathFor(port).Replace("history", "settings"), ".json");

    /// <summary>A second copy, used if the first file is damaged.</summary>
    static string CopyFor(int port) => Path.ChangeExtension(PathFor(port), ".backup.json");

    public static Settings Load(int port)
    {
        var (path, copy) = (PathFor(port), CopyFor(port));
        var saved = Read(path);
        var first = !File.Exists(path) && !File.Exists(copy);
        var s = saved ?? Read(copy) ?? Original();
        s.Port = port;
        s.Tidy();
        try
        {
            if (first) s.Save(); // so they stay when the original is removed
            else if (saved is not null && !File.Exists(copy)) File.Copy(path, copy);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return s;
    }

    static Settings? Read(string path)
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>The standard settings, with what was set in the original IP Messenger if it was used here.</summary>
    public static Settings Original(string root = @"Software\HSTools")
    {
        var s = new Settings();
        foreach (var name in new[] { "IPMsgEng", "IPMsg" })
        {
            using var k = Registry.CurrentUser.OpenSubKey($@"{root}\{name}");
            if (k?.GetValue("NickNameStr") is not string { Length: > 0 } nick) continue;
            bool On(string value, bool standard) => k.GetValue(value) is int i ? i != 0 : standard;
            string[] Texts(string list, string start)
            {
                using var l = k.OpenSubKey(list);
                return l is null ? [] : [.. l.GetValueNames().Where(n => n.StartsWith(start)).Select(n => l.GetValue(n)).OfType<string>()];
            }
            (s.Name, s.Group) = (nick, k.GetValue("GroupNameStr") as string ?? "");
            s.Sound = !On("NoBeep", !s.Sound);
            s.SoundFile = k.GetValue("SoundFile") as string ?? "";
            s.PopUp = !On("NoPopup", !s.PopUp);
            s.Seal = On("SecretCheck", s.Seal);
            s.TellOpened = On("OpenCheck", s.TellOpened);
            s.KeepHistory = On("LogCheck", s.KeepHistory);
            s.ExtraAddresses = Texts("BroadCast", "");
            if (Texts("AbsenceStr", "AbsenceStr") is { Length: > 0 } away) s.AwayMessages = away;
            break;
        }
        return s;
    }

    /// <summary>One file after the other, so there is always a whole one.</summary>
    public void Save()
    {
        Tidy();
        Directory.CreateDirectory(Path.GetDirectoryName(PathFor(Port))!);
        var text = JsonSerializer.Serialize(this, Json);
        File.WriteAllText(PathFor(Port), text);
        File.WriteAllText(CopyFor(Port), text);
    }

    public void Tidy()
    {
        Name = OneLine(Name, 40) is { Length: > 0 } n ? n : Environment.UserName;
        Group = OneLine(Group, 40);
        if (Picture?.Length > LanClient.MaxPictureBytes) Picture = null;
        AwayAfterMinutes = Math.Clamp(AwayAfterMinutes, 0, 600);
        SoundFile = SoundFile?.Trim() ?? "";
        Pinned = [.. (Pinned ?? []).Where(p => p is not null).Distinct()];
        Theme = Theme is "Light" or "Dark" ? Theme : "";
        Hotkey = Hotkey is [>= 'A' and <= 'Z'] ? Hotkey : "";
        ExtraAddresses = [.. (ExtraAddresses ?? []).Select(a => a?.Trim() ?? "").Where(IsAddress).Distinct()];
        AutoSaveMB = Math.Clamp(AutoSaveMB, 1, 10_000);
        SaveFolder = SaveFolder?.Trim() is { } f && Path.IsPathFullyQualified(f) ? f : Downloads;
        AwayMessages = [.. (AwayMessages ?? []).Select(m => OneLine(m, 200)).Where(m => m != "").Distinct()];
        if (AwayMessages.Length == 0) AwayMessages = ["Away from my desk"];
    }

    /// <summary>Four numbers with dots. Windows also accepts "5" as an address, which nobody means.</summary>
    public static bool IsAddress(string text) => text.Count(c => c == '.') == 3
        && System.Net.IPAddress.TryParse(text, out var a) && a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;

    // Names travel in packets where control characters separate the fields.
    static string OneLine(string? s, int max)
    {
        var t = string.Concat((s ?? "").Select(c => char.IsControl(c) ? ' ' : c)).Trim();
        return t.Length <= max ? t : t[..(char.IsHighSurrogate(t[max - 1]) ? max - 1 : max)].Trim();
    }

    string RunName => Port == LanClient.DefaultPort ? "IPMessenger" : $"IPMessenger-{Port}";

    /// <summary>Kept by Windows itself, for this user only.</summary>
    [JsonIgnore]
    public bool StartWithWindows
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue(RunName) is not null; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue(RunName, $"\"{Installed.Best(Port)}\" {Port} hidden");
            else k.DeleteValue(RunName, throwOnMissingValue: false);
        }
    }
}
