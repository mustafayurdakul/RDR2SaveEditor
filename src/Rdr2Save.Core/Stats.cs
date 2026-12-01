using System.Buffers.Binary;

namespace Rdr2Save.Core;

/// <summary>
/// The game's stat store: CODE section, sorted struct 83125968 {key: (joaat(stat), joaat(sub) or 0), value: s32}.
/// Names verified against the game's scripts, e.g. HONOR_CURRENT, COMPLETED/MISSIONS_CHP2.
/// </summary>
public static class Stats
{
    const uint MapStruct = 0x83125968, KeyField = 0xD8D74974, ValueField = 0xB411FA7E;

    /// <summary>Unique random encounters completed. The completion % gives credit for up to 25.</summary>
    public static readonly uint UniqueEncounters = Hashing.Joaat("UNIQUE_BEATS_COMPLETED");

    static int? Locate(SaveFile s, uint stat, uint sub)
    {
        var pso = new Pso(s.Body, s.Sections[0]);
        int keyOffset = pso.FieldOffset(MapStruct, KeyField);
        int valueOffset = pso.FieldOffset(MapStruct, ValueField);
        var hits = pso.Instances(MapStruct)
            .Where(o => BinaryPrimitives.ReadUInt32BigEndian(s.Body.AsSpan(o + keyOffset)) == stat
                     && BinaryPrimitives.ReadUInt32BigEndian(s.Body.AsSpan(o + keyOffset + 4)) == sub)
            .ToList();
        return hits.Count switch
        {
            0 => null,
            1 => hits[0] + valueOffset,
            _ => throw new InvalidDataException($"Stat {stat:X8}/{sub:X8} found {hits.Count} times."),
        };
    }

    /// <summary>Body offset of a stat's s32 value, or null if the save does not have it.</summary>
    public static int? Offset(SaveFile s, uint stat, uint sub = 0) => Locate(s, stat, sub);

    public static int? Get(SaveFile s, uint stat, uint sub = 0) =>
        Locate(s, stat, sub) is int o ? BinaryPrimitives.ReadInt32BigEndian(s.Body.AsSpan(o)) : null;

    /// <summary>Changes an existing stat; stats that are not in the save yet cannot be added.</summary>
    public static void Set(SaveFile s, uint stat, int value, uint sub = 0)
    {
        int o = Locate(s, stat, sub) ?? throw new InvalidDataException($"Stat {stat:X8}/{sub:X8} is not in this save.");
        BinaryPrimitives.WriteInt32BigEndian(s.Body.AsSpan(o), value);
    }
}
