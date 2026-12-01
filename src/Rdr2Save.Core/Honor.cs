using System.Buffers.Binary;

namespace Rdr2Save.Core;

/// <summary>
/// Honor lives in playerRPGData in S000. The game mirrors it in HONOR_CURRENT and
/// tracks the highest good and bad levels reached (flow_controller, func_1196).
/// </summary>
public static class Honor
{
    const uint RpgDataField = 0xB5D75947;                                       // playerRPGData
    const uint HonorField = 0xA53CDE40, HighestField = 0x901D4657, LowestField = 0xABB82924;   // f_35, f_36, f_37
    const uint FeatureUnlockedField = 0x1806E28A, FeatureWord0 = 0x5BFE3278; // featureUnlocked[0]
    const int WideRangeFeature = 6;

    public static readonly uint Stat = Hashing.Joaat("HONOR_CURRENT");

    /// <summary>Body offsets of the values an honor change touches in S000.</summary>
    public sealed record Layout(int Honor, int Highest, int Lowest, int? Features);

    public static Layout? Locate(SaveFile s)
    {
        foreach (var sec in s.Sections.Skip(1))
        {
            var pso = new Pso(s.Body, sec);
            if (pso.Locate(Pso.TypeInt, RpgDataField, HonorField) is not int h) continue;
            if (pso.Locate(Pso.TypeInt, RpgDataField, HighestField) is not int hi
                || pso.Locate(Pso.TypeInt, RpgDataField, LowestField) is not int lo) return null;
            return new(h, hi, lo, pso.Locate(Pso.TypeInt, FeatureUnlockedField, FeatureWord0));
        }
        return null;
    }

    static int Read(SaveFile s, int offset) => BinaryPrimitives.ReadInt32BigEndian(s.Body.AsSpan(offset));
    static void Write(SaveFile s, int offset, int value) => BinaryPrimitives.WriteInt32BigEndian(s.Body.AsSpan(offset), value);

    /// <summary>Current honor, or null when this save does not have the expected layout.</summary>
    public static int? Get(SaveFile s) => Locate(s) is { } l ? Read(s, l.Honor) : null;

    /// <summary>(highest good level, highest bad level) ever reached, 0-8; null if not found.</summary>
    public static (int Good, int Bad)? LevelsReached(SaveFile s) => Locate(s) is { } l ? (Read(s, l.Highest), Read(s, l.Lowest)) : null;

    /// <summary>Largest honor the game allows in this save (the lowest is the negative).</summary>
    public static int Limit(SaveFile s) => Limit(s, Locate(s));

    static int Limit(SaveFile save, Layout? layout)
    {
        bool unlocked = layout?.Features is int offset && (Read(save, offset) & (1 << WideRangeFeature)) != 0;
        return unlocked ? 320 : 240;
    }

    /// <summary>The honor level 0-8 of a value: one per 40 points, the same for good and bad honor (func_1398).</summary>
    public static int Level(int honor) => Math.Min(8, Math.Abs(honor) / 40);

    public static void Set(SaveFile s, int value)
    {
        var layout = Locate(s) ?? throw new InvalidDataException("Honor was not found in this save.");
        int limit = Limit(s, layout);
        if (value < -limit || value > limit) throw new ArgumentOutOfRangeException(nameof(value), $"Honor must be -{limit}..{limit} in this save.");
        Write(s, layout.Honor, value);
        if (Stats.Get(s, Stat) != null) Stats.Set(s, Stat, value);
        int level = Level(value);
        if (value > 0 && level > Read(s, layout.Highest)) Write(s, layout.Highest, level);
        if (value < 0 && level > Read(s, layout.Lowest)) Write(s, layout.Lowest, level);
    }

    /// <summary>The step on the game's honor bar, 1 (lowest) to 16 (highest), 9 = neutral (flow_controller func_1399).</summary>
    public static int Rank(int honor) => honor switch
    {
        <= -320 => 1,
        <= -280 => 2,
        <= -240 => 3,
        <= -200 => 4,
        <= -160 => 5,
        <= -120 => 6,
        <= -80 => 7,
        < 0 => 8,
        < 80 => 9,
        < 120 => 10,
        < 160 => 11,
        < 200 => 12,
        < 240 => 13,
        < 280 => 14,
        < 320 => 15,
        _ => 16,
    };
}
