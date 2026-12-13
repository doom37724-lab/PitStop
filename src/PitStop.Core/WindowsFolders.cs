using Microsoft.Win32;

namespace PitStop.Core;

/// <summary>
/// Windows' own folders, without trusting the list of variables (%SystemDrive%, %ProgramData%, %LOCALAPPDATA%...): any program
/// can change those for this account, and .NET's own answer for ProgramData follows them. Its answers for Windows and the user
/// folder don't, and the rest comes from a part of the registry only admins can change.
/// </summary>
public static class WindowsFolders
{
    public static string Windows => Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    /// <summary>The drive Windows is on, like "C:".</summary>
    public static string Drive => Windows[..2];
    public static string Profile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static string LocalAppData => Path.Combine(Profile, @"AppData\Local");
    public static string AppData => Path.Combine(Profile, @"AppData\Roaming");
    /// <summary>The folder everyone's user folders are in, normally C:\Users.</summary>
    public static string Users => FromWindows("ProfilesDirectory") ?? Drive + @"\Users";
    public static string Public => FromWindows("Public") ?? Path.Combine(Users, "Public");
    public static string ProgramData => FromWindows("ProgramData") ?? Drive + @"\ProgramData";

    static string? FromWindows(string name)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
            // read as written ("%SystemDrive%\Users"), so the drive can be filled in here instead of from the variables
            var path = (k?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string)?
                .Replace("%SystemDrive%", Drive, StringComparison.OrdinalIgnoreCase).Replace("%SystemRoot%", Windows, StringComparison.OrdinalIgnoreCase);
            return path is null || path.Contains('%') || !Path.IsPathFullyQualified(path) ? null : path;
        }
        catch { return null; }
    }
}
