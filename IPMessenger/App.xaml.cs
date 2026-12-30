using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace IPMessenger;

public partial class App : Application
{
    EventWaitHandle? showWindow;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);

    /// <summary>Usage: IPMessenger.exe [port] [hidden]. Everyone who should see each other needs the same port.</summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Look.Apply();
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
                MessageBox.Show($"The new version could not be installed. You can open the app as before.\n\n{ex.Message}", "IP Messenger", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            Shutdown();
            return;
        }
        Updates.CleanUp();

        try
        {
            var client = new LanClient(Environment.UserName, Environment.MachineName,
                Crypto.LoadOrCreateKey(), new IPEndPoint(IPAddress.Any, port));
            var window = new MainWindow(client, new History(History.PathFor(port)), Settings.Load(port));
            if (e.Args.Contains("hidden")) new WindowInteropHelper(window).EnsureHandle();
            else window.Show();
            window.Start();
            ThreadPool.RegisterWaitForSingleObject(showWindow, (_, _) => Dispatcher.BeginInvoke(window.BringBack), null, -1, false);
        }
        catch (SocketException ex)
        {
            MessageBox.Show($"Port {port} is not available. If the original IP Messenger is running, exit it from the tray and try again.\n\n{ex.Message}",
                "IP Messenger", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(1);
        }
    }
}
