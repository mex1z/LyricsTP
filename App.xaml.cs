using System;
using System.Threading;
using System.Windows;

namespace LyricsTP;

public partial class App : Application
{
    private Mutex? instance;
    private bool ownsInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool demo = Array.Exists(e.Args, argument => argument == "--demo");
        if (!demo)
        {
            instance = new Mutex(true, @"Local\LyricsTP", out ownsInstance);
            if (!ownsInstance)
            {
                Shutdown();
                return;
            }
        }

        MainWindow = new OverlayWindow(demo);
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (ownsInstance)
            instance?.ReleaseMutex();
        instance?.Dispose();
        base.OnExit(e);
    }
}
