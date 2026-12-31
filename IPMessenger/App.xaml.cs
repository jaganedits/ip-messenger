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
    EventWaitHandle? showWindow;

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
        button.SetCurrentValue(ContentControl.ContentProperty, "\uE73E"); // a tick for a moment
        await Task.Delay(1200);
        button.SetCurrentValue(ContentControl.ContentProperty, "\uE8C8");
    }

    /// <summary>From the menu of a picture, in every window.</summary>
    void CopyPicture_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.Parent is ContextMenu { PlacementTarget: FrameworkElement { DataContext: FileItem f } }) Pictures.Copy(Pictures.Load(f.Path, int.MaxValue)); // not the small one of the chat
    }

    /// <summary>Usage: IPMessenger.exe [port] [hidden]. Everyone who should see each other needs the same port.</summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Look.Apply();
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((w, _) => Look.PaintTitle((Window)w)));
        var port = e.Args.Length > 0 && ushort.TryParse(e.Args[0], out var p) && p > 0 ? p : LanClient.DefaultPort;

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
            var key = Crypto.LoadOrCreateKey();
            LanClient Open(int at) => new(Environment.UserName, Environment.MachineName, key, new IPEndPoint(IPAddress.Any, at), home: port);
            LanClient client;
            try { client = Open(settings.Beside ? port + 1 : port); }
            catch (SocketException) when (!settings.Beside) { client = Open(port + 1); } // the original is running
            var window = new MainWindow(client, new History(History.PathFor(port)), settings);
            if (e.Args.Contains("hidden")) new WindowInteropHelper(window).EnsureHandle();
            else window.Show();
            window.Start();
            ThreadPool.RegisterWaitForSingleObject(showWindow, (_, _) => Dispatcher.BeginInvoke(window.BringBack), null, -1, false);
        }
        catch (SocketException ex)
        {
            MessageWindow.Show(null, $"The ports {port} and {port + 1} are not available. Another program is using them.\n\n{ex.Message}");
            Shutdown(1);
        }
    }
}
