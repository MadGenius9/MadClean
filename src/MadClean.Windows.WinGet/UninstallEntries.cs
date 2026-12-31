using Microsoft.Win32;

namespace MadClean.Windows.WinGet;

/// <summary>Reads whether Windows lists an app as installed for everyone. Changes nothing.</summary>
internal static class UninstallEntries
{
    private const string Uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    internal static bool IsForEveryone(string productCode)
    {
        if (string.IsNullOrWhiteSpace(productCode) || productCode.Contains('\\') || Exists(RegistryHive.CurrentUser, RegistryView.Default, productCode)) return false;
        return Exists(RegistryHive.LocalMachine, RegistryView.Registry64, productCode) || Exists(RegistryHive.LocalMachine, RegistryView.Registry32, productCode);
    }

    private static bool Exists(RegistryHive hive, RegistryView view, string productCode)
    {
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var entry = root.OpenSubKey($@"{Uninstall}\{productCode}");
        return entry != null;
    }
}
