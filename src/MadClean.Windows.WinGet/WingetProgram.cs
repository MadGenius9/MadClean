namespace MadClean.Windows.WinGet;

/// <summary>
/// Finds winget.exe where Windows keeps installed packages, which ordinary programs cannot change. The usual shortcut in the
/// user's own folder could be swapped by any program, so an administrator copy must not run that one.
/// </summary>
public static class WingetProgram
{
    public static string? Find()
    {
        try
        {
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps") + Path.DirectorySeparatorChar;
            return new global::Windows.Management.Deployment.PackageManager().FindPackages("Microsoft.DesktopAppInstaller_8wekyb3d8bbwe")
                .Where(package => !package.IsResourcePackage && !package.IsBundle)
                .OrderByDescending(package => (package.Id.Version.Major, package.Id.Version.Minor, package.Id.Version.Build, package.Id.Version.Revision))
                .Select(package => Path.GetFullPath(Path.Combine(package.InstalledPath, "winget.exe")))
                .FirstOrDefault(path => path.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(path));
        }
        catch (Exception) { return null; }
    }
}
