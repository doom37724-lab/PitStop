namespace PitStop.Core.Tests;

/// <summary>These change this test program's own variables for a moment, so they never run at the same time as other tests.</summary>
[CollectionDefinition("Variables", DisableParallelization = true)] public class VariablesAlone;

[Collection("Variables")]
public class VariableTests
{
    static readonly string[] Names = ["SystemDrive", "SystemRoot", "windir", "ProgramData", "ALLUSERSPROFILE", "LOCALAPPDATA", "APPDATA", "USERPROFILE", "PUBLIC", "TEMP", "TMP", "PATH"];

    static void WithFakes(Action work)
    {
        var before = Names.Select(n => (n, v: Environment.GetEnvironmentVariable(n))).ToList();
        try { foreach (var n in Names) Environment.SetEnvironmentVariable(n, n == "SystemDrive" ? "Q:" : @"Q:\planted\" + n); work(); }
        finally { foreach (var (n, v) in before) Environment.SetEnvironmentVariable(n, v); }
    }

    static readonly string Win = Environment.GetFolderPath(Environment.SpecialFolder.Windows), Me = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    [Fact]
    public void Windows_cleaner_never_gets_folders_from_changeable_variables()      // only looks at how it would be started
    {
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        WithFakes(() =>
        {
            var psi = SystemCleanup.CleanerStart();
            Assert.Equal((Path.Combine(Win, "System32", "cleanmgr.exe"), "/sagerun:731", false), (psi.FileName, psi.Arguments, psi.UseShellExecute), Same);
            Assert.DoesNotContain(psi.Environment, v => v.Value?.StartsWith("Q:") == true);
            Assert.Equal(Path.Combine(Win, "Temp"), psi.Environment["TEMP"], true);
            Assert.Equal(Win, psi.Environment["WINDIR"], true);
            Assert.Equal(programData, psi.Environment["ProgramData"], true);
            Assert.Equal(programData, psi.Environment["ALLUSERSPROFILE"], true);
            Assert.Equal(Path.Combine(Me, @"AppData\Local"), psi.Environment["LOCALAPPDATA"], true);
        });
    }
    static bool Same((string, string, bool) a, (string, string, bool) b) => a.Item1.Equals(b.Item1, StringComparison.OrdinalIgnoreCase) && a.Item2 == b.Item2 && a.Item3 == b.Item3;

    [Fact]
    public void Other_peoples_folders_stay_protected_whatever_the_variables_say()
    {
        var users = Path.GetDirectoryName(Me)!;
        WithFakes(() =>
        {
            var places = PathGuard.FindPlaces();
            Assert.Contains(users, places.users, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain(places.folders.Concat(places.users).Concat(places.own), p => p.StartsWith("Q:"));
        });
    }
}
