using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using MadClean.App;
using MadClean.Core;
using MadClean.Windows;

namespace MadClean.WindowsSmoke;

/// <summary>
/// Runs the health check through the real window's own commands on a GitHub-hosted runner, answers No, then lets it clean
/// an old temp file. Updates stay unticked here, because update-install covers installing them.
/// </summary>
internal static class HealthCheckValidation
{
    internal static int Run()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
        {
            Console.Error.WriteLine("This cleans the real temp folder, so it only runs on a GitHub-hosted runner.");
            return 2;
        }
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
                result = await CheckAsync((MainViewModel)application.MainWindow.DataContext) ? 0 : 1;
            }
            catch (Exception error) { Console.WriteLine("FAIL stopped: " + error); }
            finally { application.Shutdown(); }
        };
        application.Run();
        return result;
    }

    private static async Task<bool> CheckAsync(MainViewModel model)
    {
        bool passed = true;
        void Check(string name, bool ok, string detail) { passed &= ok; Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}: {detail}"); }
        // The page is locked for the whole check and the whole fix, so its own flag says when they are over.
        async Task Press(ICommand command, int minutes)
        {
            if (!command.CanExecute(null)) throw new InvalidOperationException("A button that should work is off. " + model.HealthStatus);
            command.Execute(null);
            for (var end = DateTime.UtcNow.AddMinutes(minutes); !model.HealthConfirming && !model.CanTickHealth;)
            {
                if (DateTime.UtcNow > end) throw new TimeoutException(model.HealthStatus);
                await Task.Delay(500);
            }
        }

        string folder = new WindowsInventory().CleanupLocations[0].Path, marker = "madclean-health-" + Guid.NewGuid().ToString("N");
        string old = Path.Combine(folder, marker + "-old.tmp"), recent = Path.Combine(folder, marker + "-new.tmp");
        File.WriteAllBytes(old, new byte[20 * 1024 * 1024]); File.WriteAllText(recent, "madclean check");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-30));

        await Press(model.OpenHealthCheckCommand, 12);
        foreach (var row in model.HealthRows) Console.WriteLine($"  {row.Area}: {row.State}. {row.Text}");
        Check("covers every area", new[] { HealthArea.Junk, HealthArea.Updates, HealthArea.Space, HealthArea.Startup, HealthArea.Security }
            .All(area => model.HealthRows.Any(row => row.Area == area)), model.HealthStatus);
        Check("opens its page", model.SelectedPage == 18, "");
        Check("checked disk space and startup", model.HealthRows.Where(row => row.Area is HealthArea.Space or HealthArea.Startup).All(row => row.State != "Not checked"), "");
        Check("junk can be fixed", model.HealthRows.Any(row => row.Area == HealthArea.Junk && row.CanFix), "");
        Check("changed nothing by itself", File.Exists(old), "");

        foreach (var row in model.HealthRows) row.IsSelected = row.Area == HealthArea.Junk;
        await Press(model.FixHealthCommand, 1);
        Check("asks first", model.HealthConfirming && File.Exists(old), model.HealthStatus);
        await Press(model.CancelFixHealthCommand, 1);
        Check("No changes nothing", !model.HealthConfirming && File.Exists(old), model.HealthStatus);
        await Press(model.FixHealthCommand, 1);
        model.ConfirmFixHealthCommand.Execute(null);
        for (int second = 0; second < 300 && !model.CanTickHealth; second++) await Task.Delay(1000);
        Check("Yes cleans old junk", model.CanTickHealth && !File.Exists(old), model.HealthStatus);
        Check("keeps new files", File.Exists(recent), "");
        return passed;
    }
}
