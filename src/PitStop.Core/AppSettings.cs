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

    public HogLimits ToLimits() => new(CpuLimit, MemoryLimit, Minutes, CooldownMinutes);

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PitStop");
    static string FilePath => Path.Combine(Folder, "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new() : new(); }
        catch { return new(); } // a damaged settings file must never stop PitStop from opening
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, FilePath, overwrite: true);
    }
}
