using System.Threading;
using System.Windows;

namespace Alana;

public partial class App : Application
{
    private Mutex? instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        instance = new Mutex(true, @"Local\Alana.Whale.Desktop", out var firstInstance);
        if (!firstInstance)
        {
            instance.Dispose();
            instance = null;
            Shutdown();
            return;
        }

        var store = new SettingsStore();
        var settings = store.Load(out var warning);
        MainWindow = new PetWindow(store, settings, warning);
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        instance?.ReleaseMutex();
        instance?.Dispose();
        base.OnExit(e);
    }
}
