using Microsoft.Win32;

namespace Rdr2Save.Core;

/// <summary>
/// Gets the save key without storing anything on the PC: the editor is portable and the key lives only in memory.
/// It is read from the installed game's RDR2.exe, which takes about a second.
/// </summary>
public static class SaveKey
{
    // Install folders the game's launchers record. Reading them writes nothing.
    static readonly (string Key, string Value)[] InstallEntries =
    [
        (@"SOFTWARE\WOW6432Node\Rockstar Games\Red Dead Redemption 2", "InstallFolder"),
        (@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 1174180", "InstallLocation"),
    ];

    /// <summary>RDR2.exe of the installed game, or null.</summary>
    public static string? FindGameExe()
    {
        if (!OperatingSystem.IsWindows()) return null;
        foreach (var (key, value) in InstallEntries)
        {
            using var entry = Registry.LocalMachine.OpenSubKey(key);
            if (entry?.GetValue(value) is string folder && Path.Combine(folder, "RDR2.exe") is var exe && File.Exists(exe))
                return exe;
        }
        return null;
    }

    /// <summary>The key that decrypts <paramref name="savePath"/>, or null when the game is not found or has no key.</summary>
    public static byte[]? TryFind(string savePath)
    {
        if (FindGameExe() is not { } exe) return null;
        var key = KeyFinder.ScanFile(exe, KeyFinder.FindZeroBlockCiphertext(File.ReadAllBytes(savePath)));
        if (key == null) return null;
        try
        {
            SaveFile.Load(savePath, key);
            return key;
        }
        catch (Exception e) when (e is InvalidDataException or System.Security.Cryptography.CryptographicException or ArgumentException)
        {
            return null;
        }
    }

    public static byte[] Find(string savePath) => TryFind(savePath) ?? throw new InvalidOperationException(
        "No save key: RDR2.exe was not found through the game's install entries, or it did not contain the key.");
}
