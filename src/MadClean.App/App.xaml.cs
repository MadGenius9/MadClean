using System.Windows;
using MadClean.Windows;
namespace MadClean.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // An administrator copy or a scheduled cleaning does its one job and leaves without opening a window.
        if ((DriverUpdateInstaller.TryRunChild(e.Args) ?? StartupSwitches.TryRunChild(e.Args) ?? ScheduledCleaning.TryRunChild(e.Args) ?? AppSleeper.TryRunChild(e.Args)) is { } exitCode) Environment.Exit(exitCode);
        base.OnStartup(e);
    }
}
