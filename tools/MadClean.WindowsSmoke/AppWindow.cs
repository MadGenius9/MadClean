using System.Windows;
using System.Windows.Threading;
using MadClean.App;

namespace MadClean.WindowsSmoke;

/// <summary>Opens MadClean's real window and hands its model to one check. Exit code 0 only when the check says so.</summary>
internal static class AppWindow
{
    internal static int Run(Func<MainViewModel, Task<bool>> check)
    {
        int result = 1;
        var application = new MadClean.App.App();
        application.InitializeComponent();
        application.StartupUri = new Uri("/MadClean;component/MainWindow.xaml", UriKind.Relative);
        application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        application.Startup += async (_, _) =>
        {
            try
            {
                await application.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                result = await check((MainViewModel)application.MainWindow.DataContext) ? 0 : 1;
            }
            catch (Exception error) { Console.WriteLine("FAIL stopped: " + error); }
            finally { application.Shutdown(); }
        };
        application.Run();
        return result;
    }
}
