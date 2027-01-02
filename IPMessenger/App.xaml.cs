using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace IPMessenger;

public partial class App : Application
{
    EventWaitHandle? showWindow, whenToExit;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);

    async void CopyMessage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ChatLine line } button) return;
        try { Clipboard.SetText(line.Body); }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            MessageWindow.Show(null, "Another program is using the clipboard. Try again.");
            return;
        }
        await ShowTick(button);
    }

    /// <summary>Instead of the button's icon, for a moment.</summary>
    public static async Task ShowTick(Button button)
    {
        const string Tick = "\uE73E";
        if (button.Content is not string icon || icon == Tick) return;
        button.SetCurrentValue(ContentControl.ContentProperty, Tick);
        await Task.Delay(1200);
        button.SetCurrentValue(ContentControl.ContentProperty, icon);
    }

    /// <summary>From the menu of a picture, in every window.</summary>
    void CopyPicture_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.Parent is ContextMenu { PlacementTarget: FrameworkElement { DataContext: FileItem f } }) CopyPicture(f);
    }

    public static void CopyPicture(FileItem f) => Pictures.Copy(Pictures.Load(f.Path, int.MaxValue)); // not the small one of the chat

    /// <summary>Usage: IPMessenger.exe [port] [hidden]. Everyone who should see each other needs the same port.</summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Look.Apply();
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((w, _) => Look.PaintTitle((Window)w)));
        var port = e.Args.Length > 0 && ushort.TryParse(e.Args[0], out var p) && p > 0 ? p : LanClient.DefaultPort;

        if (e.Args.Contains(Installed.Uninstall))
        {
            Installed.Remove(port);
            Shutdown();
            return;
        }

        // Started a second time: bring the running window back instead.
        bool first;
        for (var tries = 60; ; tries--)
        {
            showWindow = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\IPMessenger-{port}", out first);
            if (first || tries == 0 || !e.Args.Contains(Updates.AfterUpdate)) break;
            showWindow.Dispose(); // the version before is still closing
            Thread.Sleep(250);
        }
        if (!first)
        {
            AllowSetForegroundWindow(-1);
            showWindow.Set();
            Shutdown();
            return;
        }

        if (Updates.IsDownloaded)
        {
            showWindow.Dispose();
            try { Updates.TakePlace(port); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                Updates.StartOld(port);
                MessageWindow.Show(null, $"The new version could not be installed, so the app opens as before.\n\n{ex.Message}");
            }
            Shutdown();
            return;
        }
        Updates.CleanUp();

        try
        {
            var settings = Settings.Load(port);
            Look.Use(settings.Theme);
            if (Installed.Here(port))
            {
                try { Installed.Register(settings); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { } // the app works without it
            }
            // A build of a developer is not one file and is not installed.
            else if (!e.Args.Contains("hidden") && typeof(App).Assembly.Location == "" && !OpensHere())
            {
                Shutdown();
                return;
            }

            // False if the installed app opens instead of this file, or none because the user closed the window.
            bool OpensHere()
            {
                var bringIn = false;
                if (!Installed.IsUpToDate(port))
                {
                    var offer = new InstallWindow(settings);
                    if (offer.ShowDialog() != true) return offer.OpenAnyway;
                    bringIn = offer.BringIn;
                }
                try { Installed.Start(port, bringIn); }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    MessageWindow.Show(null, $"The installed app could not be started, so this file opens instead. An antivirus program may have stopped it.\n\n{ex.Message}");
                    return true;
                }
                showWindow.Dispose();
                return false;
            }

            var key = Crypto.LoadOrCreateKey();
            LanClient Open(int at) => new(Environment.UserName, Environment.MachineName, key, new IPEndPoint(IPAddress.Any, at), home: port);
            LanClient client;
            try { client = Open(settings.Beside ? port + 1 : port); }
            catch (SocketException) when (!settings.Beside) { client = InsteadOfOriginal() ?? Open(port + 1); }

            // Two apps on one PC are two names in the list of everyone who uses the original.
            LanClient? InsteadOfOriginal()
            {
                if (Desktop.Original(port) is 0) return null;
                if (!MessageWindow.Ask(null, "The original IP Messenger is open on this PC too. Colleagues who use the original then see your name twice.\n\n"
                    + "Close the original? You can still write with everyone who uses it. Anything not sent there yet is lost.\n\n"
                    + "No keeps both open. You can change that later in the settings, under Network."))
                {
                    settings.Beside = true; // not asked again
                    try { settings.Save(); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    return null;
                }
                Desktop.Close(Desktop.Original(port)); // it may have been closed by hand meanwhile
                for (var tries = 20; tries > 0; tries--)
                {
                    try { return Open(port); }
                    catch (SocketException) { Thread.Sleep(250); }
                }
                return null;
            }

            var window = new MainWindow(client, new History(History.PathFor(port)), settings);
            if (e.Args.Contains("hidden")) new WindowInteropHelper(window).EnsureHandle();
            else window.Show();
            window.Start();
            if (e.Args.Contains(Installed.BringIn)) window.BringInOld();
            ThreadPool.RegisterWaitForSingleObject(showWindow, (_, _) => Dispatcher.BeginInvoke(window.BringBack), null, -1, false);
            ThreadPool.RegisterWaitForSingleObject(whenToExit = Installed.WhenToExit(port), (_, _) => Dispatcher.BeginInvoke(window.Exit), null, -1, false);
        }
        catch (SocketException ex)
        {
            MessageWindow.Show(null, $"The ports {port} and {port + 1} are not available. Another program is using them.\n\n{ex.Message}");
            Shutdown(1);
        }
    }
}
