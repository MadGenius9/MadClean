namespace MadClean.Core;

/// <summary>Metadata-only admission for the two known Startup folders. Never authorizes a move.</summary>
public static class StartupFolderPolicy
{
    public static bool IsSupportedRoot(string? path) =>
        ShortcutPathPolicy.NormalizeLocalPath(path, allowDriveRoot: false) is { } normalized &&
        string.Equals(path, normalized, StringComparison.OrdinalIgnoreCase);

    public static bool CanDisplay(string? name, FileAttributes attributes) =>
        (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline |
            FileAttributes.Encrypted | (FileAttributes)0x40000 | (FileAttributes)0x400000)) == 0 &&
        StartupActionPolicy.IsDisplayText(name, 255) && name is not ("." or "..") &&
        name!.IndexOfAny(['/', '\\', ':']) < 0;
}
