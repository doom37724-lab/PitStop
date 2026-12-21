using System.Text.Json;

namespace PitStop.Core;

/// <summary>The owner's settings, kept as a small readable file in %LOCALAPPDATA%\PitStop\settings.json.</summary>
public sealed record AppSettings
{
    public bool WarningsOn { get; init; } = true;
    public double CpuLimit { get; init; } = 70;
    public double MemoryLimit { get; init; } = 40;
    public double Minutes { get; init; } = 3;
    public double CooldownMinutes { get; init; } = 30;
    public bool ClockTipShown { get; init; }
    public List<string> GameModeTicked { get; init; } = [];
    public List<string> GameModeUnticked { get; init; } = [];
    public bool GameModeForce { get; init; }
    public int DownloadsAgeDays { get; init; } = 90;
    /// <summary>Folders to look for duplicates in; empty = Downloads + Desktop.</summary>
    public List<string> DuplicateFolders { get; init; } = [];
    /// <summary>Weekly look for files to clean, by the clock, when the PC is idle. Never removes anything.</summary>
    public bool WeeklyCheckOn { get; init; } = true;
    public DateTime? LastWeeklyCheck { get; init; }
    /// <summary>After a game closes, note by the clock what probably held it back. Kept only on this PC; never during a game.</summary>
    public bool AfterGameReportOn { get; init; } = true;
    /// <summary>Off until the owner switches it on: a little after the last game closes, reopen what Game mode closed ("Back to normal").</summary>
    public bool BackAfterGameOn { get; init; }
    /// <summary>When a program adds itself to startup, say so once by the clock. Never switches anything off. Known list kept only on this PC.</summary>
    public bool NewStartupNoteOn { get; init; } = true;
    /// <summary>Off until the owner switches it on: once a day, ask GitHub for the newest version number (see VersionCheck).</summary>
    public bool VersionCheckOn { get; init; }
    /// <summary>When GitHub was last asked (UTC), whatever the answer was.</summary>
    public DateTime? LastVersionCheck { get; init; }
    /// <summary>A newer version GitHub named last time, strictly checked (like 0.7.0), or null.</summary>
    public string? NewestVersion { get; init; }
    /// <summary>The version the owner was last told about by the clock, so each version gets one note.</summary>
    public string? VersionToldFor { get; init; }

    public HogLimits ToLimits() => new(CpuLimit, MemoryLimit, Minutes, CooldownMinutes);

    /// <summary>
    /// %LOCALAPPDATA%\PitStop. Developer builds can use another folder (PITSTOP_DATA_DIR), so tests never touch the real
    /// history; the version friends install ignores it, so nothing can quietly point PitStop at another history or settings.
    /// </summary>
    public static string Folder =>
#if DEBUG
        Environment.GetEnvironmentVariable("PITSTOP_DATA_DIR") is { Length: > 0 } d ? d :
#endif
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PitStop");
    static string FilePath => Path.Combine(Folder, "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try { return File.Exists(FilePath) ? (JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new()).Normalized() : new(); }
        catch { return new(); } // a damaged settings file must never stop PitStop from opening
    }

    /// <summary>A hand-edited file can hold nulls or odd numbers: fall back to safe values instead of failing later.</summary>
    public AppSettings Normalized() => this with
    {
        CpuLimit = Math.Clamp(CpuLimit, 10, 100),
        MemoryLimit = Math.Clamp(MemoryLimit, 10, 95),
        Minutes = Math.Clamp(Minutes, 1, 60),
        CooldownMinutes = Math.Clamp(CooldownMinutes, 1, 24 * 60),
        DownloadsAgeDays = Math.Clamp(DownloadsAgeDays, 7, 3650),
        GameModeTicked = GameModeTicked ?? [],
        GameModeUnticked = GameModeUnticked ?? [],
        DuplicateFolders = DuplicateFolders ?? [],
        // a hand-edited number must never reach the screen: only strictly checked version numbers are kept
        NewestVersion = AppVersionNumber.TryParse(NewestVersion, out var nv) ? nv.ToString() : null,
        VersionToldFor = AppVersionNumber.TryParse(VersionToldFor, out var tv) ? tv.ToString() : null,
    };

    static readonly object SaveLock = new();

    public void Save()
    {
        lock (SaveLock) // the window and background work can save at the same moment; they share one temp file
        {
            Directory.CreateDirectory(Folder);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, FilePath, overwrite: true);
        }
    }
}
