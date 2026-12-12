using System.Windows;
using System.Threading;

namespace TodoCloud.Desktop;

public partial class App : Application
{
    private EventWaitHandle? _activate;
    private RegisteredWaitHandle? _listener;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // A refresh token can only be used once. Keep one owner of the saved session.
        _activate = new EventWaitHandle(false, EventResetMode.AutoReset, "TodoCloud.Desktop.Activate",
            new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true }, out var first);
        if (!first)
        {
            _activate.Set();
            Shutdown();
            return;
        }

        MainWindow = new MainWindow();
        MainWindow.Show();
        _listener = ThreadPool.RegisterWaitForSingleObject(_activate, (_, _) =>
            Dispatcher.InvokeAsync(() =>
            {
                if (MainWindow is not { } window) return;
                if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                window.Activate();
            }), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _listener?.Unregister(null);
        _activate?.Dispose();
        base.OnExit(e);
    }
}
