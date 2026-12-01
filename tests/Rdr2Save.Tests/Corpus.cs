using System.Text.RegularExpressions;
using Rdr2Save.Core;

namespace Rdr2Save.Tests;

/// <summary>
/// Real saves on this PC: the game's profile folder (slots, the game's .bak copies and backups made by earlier
/// editor versions), the project's test-saves and profile-backups. Tests only read them; anything that writes
/// works on a temp copy.
/// </summary>
public static class Corpus
{
    public static string RepoRoot { get; } = FindRepoRoot();

    static string FindRepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "RDR2SaveEditor.sln"))) return d.FullName;
        throw new InvalidOperationException("RDR2SaveEditor.sln not found above the test output folder.");
    }

    // Read from the installed game once per test run, the way the app gets it; nothing is stored.
    static readonly Lazy<byte[]> key = new(() => SaveKey.Find(Path.Combine(FullDir, "SRDR30015")));
    public static byte[] Key => key.Value;

    static readonly Regex SaveName = new(@"^SRDR3\d{4}(\..*\.bak|\.bak)?$");

    public static IReadOnlyList<string> Files { get; } = new[] { SaveSlots.ProfilesRoot, Path.Combine(RepoRoot, "test-saves"), Path.Combine(RepoRoot, "profile-backups") }
        .Where(Directory.Exists)
        .SelectMany(d => Directory.EnumerateFiles(d, "SRDR3*", SearchOption.AllDirectories))
        .Where(f => SaveName.IsMatch(Path.GetFileName(f)))
        // test-saves/A_body_byte has a deliberately stale checksum (the game rejected it); it is tested separately.
        .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}A_body_byte{Path.DirectorySeparatorChar}"))
        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
        .ToList();

    public static string Stale => Path.Combine(RepoRoot, "test-saves", "A_body_byte", "SRDR30000");

    /// <summary>test-saves/FULL_100: a downloaded 100% save from another player (epilogue, honor 320, edited wallet).</summary>
    public static string FullDir => Path.Combine(RepoRoot, "test-saves", "FULL_100");

    public static bool IsThirdParty(string file) => file.StartsWith(FullDir, StringComparison.OrdinalIgnoreCase);

    /// <summary>Supplies each fixture path as a separate xUnit test case.</summary>
    public static TheoryData<string> All()
    {
        var paths = new TheoryData<string>();
        foreach (var file in Files) paths.Add(file);
        return paths;
    }

    /// <summary>The user's own saves as copied before any editing (profile-backups); they never change.</summary>
    public static IReadOnlyList<string> Unedited { get; } = Files
        .Where(f => f.Contains($"{Path.DirectorySeparatorChar}profile-backups{Path.DirectorySeparatorChar}")).ToList();

    /// <summary>A fixed unedited save (the newest of profile-backups) copied to a fresh temp folder. The live profile
    /// is not used: its contents change whenever the user plays or swaps saves.</summary>
    public static string TempCopy(out string dir)
    {
        var src = Unedited.OrderByDescending(File.GetLastWriteTimeUtc).First();
        dir = Path.Combine(Path.GetTempPath(), "rdr2-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var dst = Path.Combine(dir, "SRDR30000");
        File.Copy(src, dst);
        return dst;
    }
}
