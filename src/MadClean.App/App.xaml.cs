using System.Windows;
using MadClean.Windows;
namespace MadClean.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // The administrator copy that installs drivers does its one job and leaves without opening a window.
        if (DriverUpdateInstaller.TryRunChild(e.Args) is { } exitCode) Environment.Exit(exitCode);
        base.OnStartup(e);
    }
}
