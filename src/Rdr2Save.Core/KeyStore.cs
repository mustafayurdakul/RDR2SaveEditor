namespace Rdr2Save.Core;

/// <summary>Where the AES key lives: next to the executable, or %APPDATA%\Rdr2SaveEditor (shared by CLI and GUI).</summary>
public static class KeyStore
{
    public static string AppDataPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rdr2SaveEditor", "save.key");

    static IEnumerable<string> Candidates => new[] { Path.Combine(AppContext.BaseDirectory, "save.key"), AppDataPath };

    public static string? FindPath() => Candidates.FirstOrDefault(File.Exists);

    public static byte[]? TryLoad() => FindPath() is { } p ? File.ReadAllBytes(p) : null;

    public static byte[] Load() => TryLoad() ?? throw new FileNotFoundException(
        $"No save.key found (looked in {string.Join(" and ", Candidates)}). Run 'findkey' first.");

    public static string Store(byte[] key)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(AppDataPath)!);
        File.WriteAllBytes(AppDataPath, key);
        return AppDataPath;
    }
}
