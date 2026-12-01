namespace Rdr2Save.Core;

public static class Hashing
{
    public static uint Joaat(ReadOnlySpan<byte> data, uint seed = 0)
    {
        uint hash = seed;
        foreach (byte value in data) hash = Mix(hash, value);
        return Finish(hash);
    }

    /// <summary>Save checksums sign-extend each byte, matching the game's signed C char.</summary>
    public static uint JoaatSigned(ReadOnlySpan<byte> data, uint seed = 0)
    {
        uint hash = seed;
        foreach (byte value in data) hash = Mix(hash, unchecked((uint)(sbyte)value));
        return Finish(hash);
    }

    /// <summary>Game names use the lowercase ASCII spelling.</summary>
    public static uint Joaat(string s)
    {
        uint hash = 0;
        foreach (char value in s)
        {
            char lower = value is >= 'A' and <= 'Z' ? (char)(value + ('a' - 'A')) : value;
            hash = Mix(hash, (byte)lower);
        }
        return Finish(hash);
    }

    static uint Mix(uint hash, uint value)
    {
        hash += value;
        hash += hash << 10;
        return hash ^ (hash >> 6);
    }

    static uint Finish(uint hash)
    {
        hash += hash << 3;
        hash ^= hash >> 11;
        return hash + (hash << 15);
    }
}
