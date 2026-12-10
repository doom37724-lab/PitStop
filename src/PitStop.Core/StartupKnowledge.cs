namespace PitStop.Core;

/// <summary>
/// What common startup apps are and whether they need to start with Windows. Built into PitStop; nothing is looked up online.
/// Verdicts: "Not needed" (it can start when you open it), "Your choice" (depends how you use it), "Keep on" (hardware or Windows needs it).
/// </summary>
public static class StartupKnowledge
{
    const string NotNeeded = "Not needed", Choice = "Your choice", Keep = "Keep on", Unsure = "Not sure";

    static readonly Dictionary<string, (string what, string verdict, string why)> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["steam"] = ("Steam game store and launcher", NotNeeded, "It opens by itself when you start a Steam game."),
        ["epicgameslauncher"] = ("Epic Games launcher", NotNeeded, "Open it when you want to play an Epic game."),
        ["battle.net"] = ("Blizzard's Battle.net launcher", NotNeeded, "Open it when you want to play."),
        ["eadesktop"] = ("EA app (game launcher)", NotNeeded, "Open it when you want to play."),
        ["upc"] = ("Ubisoft Connect launcher", NotNeeded, "Open it when you want to play."),
        ["galaxyclient"] = ("GOG Galaxy launcher", NotNeeded, "Open it when you want to play."),
        ["curseforge"] = ("CurseForge mod manager", NotNeeded, "Open it when you want to manage mods."),
        ["robloxplayerbeta"] = ("Roblox", NotNeeded, "Roblox opens when you join a game."),
        ["riotclientservices"] = ("Riot game launcher", NotNeeded, "Open it when you want to play."),
        ["discord"] = ("Discord chat", Choice, "Keep it on only if you want messages and calls right after you sign in."),
        ["slack"] = ("Slack chat", Choice, "Keep it on if you use it for work every day."),
        ["ms-teams"] = ("Microsoft Teams", Choice, "Keep it on only if you use Teams for work or school."),
        ["teams"] = ("Microsoft Teams", Choice, "Keep it on only if you use Teams for work or school."),
        ["zoom"] = ("Zoom meetings", NotNeeded, "Zoom opens when you click a meeting link."),
        ["skype"] = ("Skype", NotNeeded, "Open it when you need it."),
        ["whatsapp"] = ("WhatsApp", Choice, "Keep it on if you want messages straight away."),
        ["telegram"] = ("Telegram", Choice, "Keep it on if you want messages straight away."),
        ["spotify"] = ("Spotify music", NotNeeded, "Open it when you want music."),
        ["itunes"] = ("iTunes", NotNeeded, "Open it when you need it."),
        ["opera"] = ("Opera browser (starting early)", NotNeeded, "Starts the browser in the background so it opens a little faster. Uses memory all the time."),
        ["browser_assistant"] = ("Opera's browser assistant", NotNeeded, "A helper Opera adds. The browser works without it."),
        ["chrome"] = ("Google Chrome (starting early)", NotNeeded, "The browser works the same if it starts when you open it."),
        ["msedge"] = ("Microsoft Edge (starting early)", NotNeeded, "Loads Edge in the background so it opens faster. Uses memory all the time."),
        ["firefox"] = ("Firefox (starting early)", NotNeeded, "The browser works the same if it starts when you open it."),
        ["brave"] = ("Brave browser (starting early)", NotNeeded, "The browser works the same if it starts when you open it."),
        ["onedrive"] = ("OneDrive cloud sync", Choice, "Keeps your OneDrive files synced. Turn it off only if you don't need syncing all the time."),
        ["googledrivefs"] = ("Google Drive sync", Choice, "Keeps your Google Drive files synced. Turn it off only if you don't need syncing all the time."),
        ["dropbox"] = ("Dropbox sync", Choice, "Keeps your Dropbox files synced. Turn it off only if you don't need syncing all the time."),
        ["wallpaper64"] = ("Wallpaper Engine (live wallpaper)", Choice, "Without it your live wallpaper won't start. It uses some graphics card."),
        ["wallpaper32"] = ("Wallpaper Engine (live wallpaper)", Choice, "Without it your live wallpaper won't start. It uses some graphics card."),
        ["nzxt cam"] = ("NZXT CAM (fans, cooler, lights)", Choice, "If your NZXT cooler, fans or lights need it to run right, keep it on."),
        ["icue"] = ("Corsair iCUE (lights, fans, keyboard)", Choice, "Without it your Corsair lights and fan curves may stay on their defaults."),
        ["lghub"] = ("Logitech G HUB (mouse, keyboard, headset)", Choice, "Your device settings mostly stay, but some features need it running."),
        ["armourycrate"] = ("ASUS Armoury Crate", Choice, "Controls ASUS lights and fan modes."),
        ["razer synapse 3"] = ("Razer Synapse", Choice, "Controls Razer device lights and settings."),
        ["signalrgb"] = ("SignalRGB lighting", Choice, "Without it your lights stay on their default colours."),
        ["amdnoisesuppression"] = ("AMD microphone noise suppression", Choice, "Keep it on if you use AMD's noise removal on your mic."),
        ["insights capture"] = ("Insights Capture (game clip recorder)", NotNeeded, "Start it when you want to record clips."),
        ["creative cloud"] = ("Adobe Creative Cloud", NotNeeded, "Adobe apps still work when you open them."),
        ["adobegcclient"] = ("Adobe licence checker", NotNeeded, "Adobe apps check your licence when you open them."),
        ["ccxprocess"] = ("Adobe helper", NotNeeded, "Adobe apps still work when you open them."),
        ["securityhealthsystray"] = ("Windows Security icon", Keep, "Shows Windows Security's warnings. Part of Windows."),
        ["rtkauduservice64"] = ("Realtek audio helper", Keep, "Part of your sound driver."),
        ["rtkaudueservice64"] = ("Realtek audio helper", Keep, "Part of your sound driver."),
        ["igfxtray"] = ("Intel graphics helper", Keep, "Part of your graphics driver."),
        ["nvbackend"] = ("NVIDIA helper", Keep, "Part of your graphics driver."),
        ["radeonsoftware"] = ("AMD Radeon Software", Keep, "Part of your AMD graphics driver tools."),
        ["pitstop"] = ("PitStop (this app)", Choice, "Lets PitStop warn you about apps hogging your PC."),
    };

    public static (string what, string verdict, string why) Lookup(string exeKey, string entryName, string? publisher)
    {
        if (Known.TryGetValue(exeKey, out var k)) return k;
        if (Known.TryGetValue(entryName, out k)) return k;
        if (entryName.StartsWith("MicrosoftEdgeAutoLaunch", StringComparison.OrdinalIgnoreCase)) return Known["msedge"];
        var maker = string.IsNullOrWhiteSpace(publisher) ? "an unknown maker (the file doesn't say)" : publisher;
        return ("PitStop doesn't know this one", Unsure, $"Made by {maker}. Look it up before turning it off.");
    }
}
