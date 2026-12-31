using System.Runtime.InteropServices;

namespace IPMessenger;

/// <summary>What Windows knows about the person at the PC.</summary>
static partial class Desktop
{
    struct LastInput { public uint Size, Time; }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLastInputInfo(ref LastInput info);

    [LibraryImport("shell32.dll")]
    private static partial int SHQueryUserNotificationState(out int state);

    struct Flashing { public int Size; public nint Window; public int How, Times, Speed; }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FlashWindowEx(in Flashing how);

    /// <summary>Makes the taskbar button blink a few times. It stays coloured until the window is opened.</summary>
    public static void Flash(nint window) => FlashWindowEx(new Flashing { Size = Marshal.SizeOf<Flashing>(), Window = window, How = 2, Times = 6 });

    /// <summary>The window the user is working in.</summary>
    [LibraryImport("user32.dll", EntryPoint = "GetForegroundWindow")]
    public static partial nint Foreground();

    /// <summary>Goes up whenever something is copied.</summary>
    [LibraryImport("user32.dll", EntryPoint = "GetClipboardSequenceNumber")]
    public static partial uint CopyCount();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(nint window, int id);

    /// <summary>Makes Ctrl+Alt+letter send <see cref="HotkeyMessage"/> to the window. Empty removes it. False if another program has it.</summary>
    public static bool SetHotkey(nint window, string letter)
    {
        UnregisterHotKey(window, 1);
        return letter == "" || RegisterHotKey(window, 1, 0x4003, letter[0]); // Alt, Ctrl, no repeat
    }
    public const int HotkeyMessage = 0x312;

    [LibraryImport("user32.dll", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindow(string kind, string? title);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessage(nint window, uint message, nint w, nint l);

    /// <summary>The hidden main window of the original IP Messenger on this port. 0 if it is not running.</summary>
    public static nint Original(int port) => FindWindow(port == LanClient.DefaultPort ? "ipmsg_class" : $"ipmsg_class_{port}", null);

    /// <summary>Asks a program to close, as its own installer does. It tells the others that it leaves.</summary>
    public static void Close(nint window) => PostMessage(window, 0x10, 0, 0);

    /// <summary>Plays a .wav file, or the Windows sound if there is none or it is unusable. False if it was unusable.</summary>
    public static bool Play(string file)
    {
        try
        {
            if (file != "") { new System.Media.SoundPlayer(file).Play(); return true; }
        }
        catch (Exception ex) when (ex is System.IO.IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or UriFormatException or TimeoutException) { }
        System.Media.SystemSounds.Asterisk.Play();
        return file == "";
    }

    /// <summary>Time since the mouse or keyboard was last used.</summary>
    public static TimeSpan Idle
    {
        get
        {
            var info = new LastInput { Size = 8 };
            return GetLastInputInfo(ref info) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time)) : TimeSpan.Zero;
        }
    }

    /// <summary>A full-screen app, game or presentation is running, so private messages must not pop up.</summary>
    public static bool Presenting => SHQueryUserNotificationState(out var state) == 0 && state is (2 or 3 or 4);
}
