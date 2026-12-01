using System.Text.RegularExpressions;

namespace Rdr2Save.Core;

/// <summary>Finds save files in Documents\Rockstar Games\Red Dead Redemption 2\Profiles\&lt;id&gt;\SRDR3xxxx.</summary>
public static class SaveSlots
{
    public static string ProfilesRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Rockstar Games", "Red Dead Redemption 2", "Profiles");

    static readonly Regex SlotName = new(@"^SRDR3\d{4}$");

    /// <summary>Main slot files only (no game .bak or editor backups), newest first. Unreadable folders are skipped.</summary>
    public static IReadOnlyList<string> Find()
    {
        var found = new List<string>();
        try
        {
            if (!Directory.Exists(ProfilesRoot)) return found;
            foreach (var d in Directory.GetDirectories(ProfilesRoot))
            {
                try { found.AddRange(Directory.GetFiles(d, "SRDR3*").Where(f => SlotName.IsMatch(Path.GetFileName(f)))); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return found.OrderByDescending(File.GetLastWriteTimeUtc).ToList();
    }
}
