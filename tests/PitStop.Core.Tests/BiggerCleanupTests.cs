using PitStop.Core;
using Xunit;

namespace PitStop.Core.Tests;

public class BiggerCleanupTests
{
    [Theory]
    [InlineData("Spotify 1.2.3 (x64)", "spotify")]
    [InlineData("Python 3.14.10 (64-bit)", "python")]
    [InlineData("7-Zip 24.08 x64", "7-zip")]
    public void Group_names_ignore_versions_and_bits(string name, string group) => Assert.Equal(group, InstalledApps.GroupName(name));

    [Fact]
    public void Runtimes_and_32_64_pairs_are_kept_real_doubles_are_flagged()
    {
        InstalledApp A(string n, string v, int day) => new(n + v, n, null, v, new DateTime(2026, 1, day), 1, "x.exe", false, InstalledApps.GroupName(n));
        var groups = InstalledApps.Twice([
            A("Microsoft Visual C++ 2015 Redistributable (x64)", "14.1", 1), A("Microsoft Visual C++ 2015 Redistributable (x86)", "14.1", 1),
            A("Some Tool", "1.0", 1), A("Some Tool (x64)", "1.0", 1),
            A("Game Launcher", "1.0", 1), A("Game Launcher 2.0", "2.0", 5)]);
        Assert.True(groups.Single(g => g.Name.StartsWith("Microsoft")).KeepAll);
        Assert.True(groups.Single(g => g.Name.StartsWith("Some Tool")).KeepAll);
        Assert.False(groups.Single(g => g.Name.StartsWith("Game Launcher")).KeepAll);
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\unins000.exe\" /SILENT", "C:\\Program Files\\App\\unins000.exe", "/SILENT")]
    [InlineData("MsiExec.exe /I{1234-ABCD}", "MsiExec.exe", "/X{1234-ABCD}")]
    [InlineData("C:\\Program Files\\App\\uninstall.exe --remove", "C:\\Program Files\\App\\uninstall.exe", "--remove")]
    public void Uninstall_commands_are_split_and_msi_repair_becomes_remove(string cmd, string exe, string args)
    {
        var (e, a) = InstalledApps.SplitCommand(cmd);
        Assert.Equal(exe, e); Assert.Equal(args, a);
    }

    [Fact]
    public void Windows_cleaner_refuses_anything_not_on_the_list()
    {
        var (ok, error) = SystemCleanup.Clean(["windows-old", "DownloadsFolder"]);
        Assert.False(ok); Assert.Contains("Refused", error);
        Assert.False(SystemCleanup.Clean([]).ok);
    }

    [Fact]
    public void Drive_walk_skips_program_project_and_mod_folders()
    {
        var root = Directory.CreateTempSubdirectory("pitstop-walk-").FullName;
        try
        {
            void Make(string rel) { var p = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, "x"); }
            Make(@"photos\a.jpg");
            Make(@"game\game.exe"); Make(@"game\data.bin");
            Make(@"proj\.git\HEAD"); Make(@"proj\readme.md");
            Make(@"vault\.obsidian\app.json"); Make(@"vault\note.md");
            Make(@"modpack\mods\cool.jar"); Make(@"modpack\mods\other.jar");
            Make(@"tool\run.py"); Make(@"tool\model.bin");
            var found = Cleanup.DriveFiles(root, default).Select(f => Path.GetRelativePath(root, f.FullName)).ToList();
            Assert.Equal([@"photos\a.jpg"], found);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Storage_map_adds_up_folder_sizes()
    {
        var root = Directory.CreateTempSubdirectory("pitstop-storage-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "big", "inner"));
            File.WriteAllBytes(Path.Combine(root, "big", "inner", "a.dat"), new byte[3000]);
            File.WriteAllBytes(Path.Combine(root, "big", "b.dat"), new byte[1000]);
            File.WriteAllBytes(Path.Combine(root, "small.dat"), new byte[10]);
            var map = new StorageMap();
            var lvl = map.Open(root);
            Assert.Equal(4010, lvl.Bytes);
            Assert.Equal(3, lvl.Files);
            Assert.Equal("big", lvl.Entries[0].Name);
            Assert.Equal(4000, lvl.Entries[0].Bytes);
            Assert.Equal(3000, map.Open(Path.Combine(root, "big")).Entries[0].Bytes);
        }
        finally { Directory.Delete(root, true); }
    }
}
