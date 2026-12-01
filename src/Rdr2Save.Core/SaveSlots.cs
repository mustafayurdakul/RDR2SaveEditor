using System.Text.RegularExpressions;

namespace Rdr2Save.Core;

/// <summary>Finds save files in Documents\Rockstar Games\Red Dead Redemption 2\Profiles\&lt;id&gt;\SRDR3xxxx.</summary>
public static class SaveSlots
{
    public static string ProfilesRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Rockstar Games", "Red Dead Redemption 2", "Profiles");

    static readonly Regex SlotName = new(@"^SRDR3\d{4}$");

    /// <summary>The slots in the game's own save folder, newest first.</summary>
    public static IReadOnlyList<string> Find() => FindIn(ProfilesRoot);

    /// <summary>
    /// Main slot files (no .bak copies) in <paramref name="folder"/> or up to three levels below it, so the game
    /// folder, its Profiles folder or a single profile all work. Newest first. Unreadable folders are skipped.
    /// </summary>
    public static IReadOnlyList<string> FindIn(string folder)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true };
        try
        {
            return Directory.EnumerateFiles(folder, "SRDR3*", options)
                .Where(f => SlotName.IsMatch(Path.GetFileName(f)))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }
}
