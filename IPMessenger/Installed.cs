using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace IPMessenger;

/// <summary>
/// The app installs itself, for this user only, so no administrator is needed: a copy in its own folder, icons, and a line in Windows' list of
/// installed apps. An app with a port of its own is another app, with its own folder and names.
/// </summary>
public static class Installed
{
    /// <summary>Usage: IPMessenger.exe port uninstall. Windows starts this from its list of apps.</summary>
    public const string Uninstall = "uninstall";
    /// <summary>At the first start: copy the messages of the original IP Messenger.</summary>
    public const string BringIn = "bring-in";

    static string Suffix(int port) => port == LanClient.DefaultPort ? "" : $"-{port}";
    static string Name(int port) => port == LanClient.DefaultPort ? "IP Messenger" : $"IP Messenger ({port})";
    static string ListKey(int port) => $@"Software\Microsoft\Windows\CurrentVersion\Uninstall\IPMessenger{Suffix(port)}";
    static string Folder(int port) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", $"IPMessenger{Suffix(port)}");
    static string Exe(int port) => Path.Combine(Folder(port), "IPMessenger.exe");

    /// <summary>This is the installed app, not a file that was only downloaded.</summary>
    public static bool Here(int port) => Exe(port).Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);

    public static bool IsThere(int port) => File.Exists(Exe(port));

    /// <summary>The installed app if there is one, or else this file.</summary>
    public static string Best(int port) => IsThere(port) ? Exe(port) : Environment.ProcessPath!;

    /// <summary>The installed one is newer than this file, or the same.</summary>
    public static bool IsUpToDate(int port)
    {
        if (!IsThere(port)) return false;
        var v = FileVersionInfo.GetVersionInfo(Exe(port));
        var there = new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart);
        return there > Updates.Current || there == Updates.Current && new FileInfo(Exe(port)).Length == new FileInfo(Environment.ProcessPath!).Length;
    }

    /// <summary>It waits until this app has closed.</summary>
    public static void Start(int port, bool bringIn) => Process.Start(Exe(port), bringIn ? [$"{port}", Updates.AfterUpdate, BringIn] : [$"{port}", Updates.AfterUpdate]);

    /// <exception cref="IOException">Or UnauthorizedAccessException or COMException: it cannot be installed.</exception>
    public static void Install(Settings settings, bool desktop)
    {
        var port = settings.Port;
        Directory.CreateDirectory(Folder(port));
        var copy = Exe(port) + ".tmp"; // so there is always a whole file
        File.Copy(Environment.ProcessPath!, copy, overwrite: true);
        File.Move(copy, Exe(port), overwrite: true);
        foreach (var place in desktop ? new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory } : [Environment.SpecialFolder.Programs])
            Shortcut.Write(Links(place, port).First(l => !File.Exists(l) || IsOurs(l, port)), Exe(port), port == LanClient.DefaultPort ? "" : $"{port}");
        Register(settings);
    }

    /// <summary>Also at every start of the installed app, because an update changes its version.</summary>
    public static void Register(Settings settings)
    {
        var port = settings.Port;
        using var k = Registry.CurrentUser.CreateSubKey(ListKey(port));
        k.SetValue("DisplayName", Name(port));
        k.SetValue("DisplayVersion", FileVersionInfo.GetVersionInfo(Exe(port)).FileVersion is { } v ? v[..v.LastIndexOf('.')] : "");
        k.SetValue("DisplayIcon", Exe(port));
        k.SetValue("Publisher", "Jagan Murugaiyan");
        k.SetValue("InstallLocation", Folder(port));
        k.SetValue("UninstallString", $"\"{Exe(port)}\" {port} {Uninstall}");
        k.SetValue("EstimatedSize", (int)(new FileInfo(Exe(port)).Length / 1024));
        k.SetValue("NoModify", 1);
        k.SetValue("NoRepair", 1);
        if (settings.StartWithWindows) settings.StartWithWindows = true; // from its new place
    }

    /// <summary>The original IP Messenger may have an icon with this name. Then ours gets another one.</summary>
    static string[] Links(Environment.SpecialFolder place, int port) =>
        [.. new[] { "", " 2", " 3" }.Select(n => Path.Combine(Environment.GetFolderPath(place), $"{Name(port)}{n}.lnk"))];

    static bool IsOurs(string link, int port) => File.Exists(link) && Exe(port).Equals(Shortcut.Target(link), StringComparison.OrdinalIgnoreCase);

    static string ExitEvent(int port) => $@"Local\IPMessenger-{port}-exit";

    /// <summary>The app closes itself when it is being uninstalled.</summary>
    public static EventWaitHandle WhenToExit(int port) => new(false, EventResetMode.AutoReset, ExitEvent(port));

    /// <summary>The installed app is running, besides this process.</summary>
    static bool IsRunning(int port) => Process.GetProcessesByName("IPMessenger").Any(p =>
    {
        using (p)
            try { return p.Id != Environment.ProcessId && Exe(port).Equals(p.MainModule?.FileName, StringComparison.OrdinalIgnoreCase); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; } // it just closed, or belongs to someone else
    });

    /// <summary>Asks first. Messages, pictures and settings stay.</summary>
    public static void Remove(int port)
    {
        if (!MessageWindow.Ask(null, $"Uninstall {Name(port)} from this PC?\n\nYour messages, pictures and settings stay in {Path.GetDirectoryName(History.PathFor(port))}. If you don't want them, delete that folder yourself.")) return;
        var asked = false;
        for (var tries = 240; ; tries--) // it may still be starting, or have a question about files first
        {
            var listens = EventWaitHandle.TryOpenExisting(ExitEvent(port), out var exit);
            using (exit)
                if (listens && !asked) asked = exit!.Set(); // once, or it would ask its question again and again
            if (!listens && !IsRunning(port)) break;
            if (tries == 0) { MessageWindow.Show(null, $"{Name(port)} is still open, so it was not uninstalled. Close it and try again."); return; }
            Thread.Sleep(250);
        }
        try
        {
            foreach (var link in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory }.SelectMany(p => Links(p, port)).Where(l => IsOurs(l, port)))
                File.Delete(link);
            Settings.Load(port).StartWithWindows = false;
            Registry.CurrentUser.DeleteSubKeyTree(ListKey(port), throwOnMissingSubKey: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or System.Security.SecurityException)
        {
            MessageWindow.Show(null, $"{Name(port)} could not be uninstalled completely.\n\n{ex.Message}");
            return;
        }
        MessageWindow.Show(null, $"{Name(port)} is uninstalled.");
        if (!Here(port)) return;
        // A running file cannot delete itself, so Windows does it in a moment. The folder goes only if nothing else is in it.
        var later = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            "/d /c \"(for /l %i in (1,1,30) do @if exist \"%IPM_EXE%\" (del /f /q \"%IPM_EXE%\" & ping -n 2 127.0.0.1)) & rd \"%IPM_DIR%\"\"")
        { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory };
        (later.Environment["IPM_EXE"], later.Environment["IPM_DIR"]) = (Exe(port), Folder(port));
        Process.Start(later);
    }
}

/// <summary>Windows' own shortcut files.</summary>
public static class Shortcut
{
    public static void Write(string file, string target, string arguments)
    {
        var link = (IShellLink)new ShellLink();
        link.SetPath(target);
        link.SetArguments(arguments);
        link.SetWorkingDirectory(Path.GetDirectoryName(target)!);
        link.SetDescription("Messages in the local network");
        ((IPersistFile)link).Save(file, true);
    }

    /// <summary>What it opens. Empty if that is not a file.</summary>
    public static string Target(string file)
    {
        var link = (IShellLink)new ShellLink();
        ((IPersistFile)link).Load(file, 0);
        var path = new StringBuilder(1024);
        link.GetPath(path, path.Capacity, 0, 0);
        return path.ToString();
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    class ShellLink;

    // Every method up to the last one used, in the order of Windows.
    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    interface IShellLink
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, nint data, uint flags);
        void GetIDList(out nint list);
        void SetIDList(nint list);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int size);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string path);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int size);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetHotkey(out short key);
        void SetHotkey(short key);
        void GetShowCmd(out int how);
        void SetShowCmd(int how);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(nint window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010B-0000-0000-C000-000000000046")]
    interface IPersistFile
    {
        void GetClassID(out Guid id);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string file, [MarshalAs(UnmanagedType.Bool)] bool remember);
    }
}
