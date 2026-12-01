using System.Buffers.Binary;

namespace Rdr2Save.Core;

/// <summary>
/// Stored mission result. 3/4/5 confirmed against the in-game Progress menu (bronze/silver/gold).
/// 2 = completed, no medal (bounties, camp item requests, Arcadia for Amateurs). The scripts write 0 only to undo the
/// Special Edition job CABR01 when that edition is gone; 1 was never seen.
/// </summary>
public enum Medal { Value0 = 0, Value1 = 1, NoMedal = 2, Bronze = 3, Silver = 4, Gold = 5 }

public sealed record MissionEntry(int Index, int Offset, uint Hash, Medal Medal, uint Timestamp)
{
    public MissionInfo? Info => MissionCatalog.Find(Hash);
    public string Code => Info?.Code ?? $"{Hash:X8}";
    public string Title => Info?.Title ?? $"Unknown mission ({Hash:X8})";
    public int GroupOrder => MissionCatalog.GroupOrder(Info);
    public string GroupName => MissionCatalog.GroupName(GroupOrder);
    /// <summary>Only graded missions (bronze/silver/gold) can be changed; no-medal entries stay as they are.</summary>
    public bool HasMedal => Medal is Medal.Bronze or Medal.Silver or Medal.Gold;
}

/// <summary>
/// Completed missions: CODE section, struct 8ABD2499 field "missions" (array), elements struct 03A83D72
/// { name: joaat(code), medal: enum 178A6A5F, timestamp }. One entry is appended per completed mission.
/// </summary>
public static class Missions
{
    const uint EntryStruct = 0x03A83D72, NameField = 0xE6E17F14, MedalField = 0xE4BB5967, TimeField = 0x4CA303AA;

    public static IReadOnlyList<MissionEntry> Read(SaveFile s)
    {
        var pso = new Pso(s.Body, s.Sections[0]);
        int name = pso.FieldOffset(EntryStruct, NameField);
        int medal = pso.FieldOffset(EntryStruct, MedalField);
        int timestamp = pso.FieldOffset(EntryStruct, TimeField);
        uint ReadWord(int offset) => BinaryPrimitives.ReadUInt32BigEndian(s.Body.AsSpan(offset));

        return pso.Instances(EntryStruct).Select((offset, index) => new MissionEntry(
            index, offset + medal, ReadWord(offset + name), (Medal)ReadWord(offset + medal), ReadWord(offset + timestamp))).ToList();
    }

    public static void SetMedal(SaveFile s, MissionEntry e, Medal m)
    {
        if (!e.HasMedal) throw new InvalidOperationException($"{e.Title} has no medal to change.");
        if (m is not (Medal.Bronze or Medal.Silver or Medal.Gold)) throw new ArgumentOutOfRangeException(nameof(m), "Medal must be bronze, silver or gold.");
        if (BinaryPrimitives.ReadUInt32BigEndian(s.Body.AsSpan(e.Offset)) != (uint)e.Medal)
            throw new InvalidOperationException("Mission entry is stale; read the missions again.");
        BinaryPrimitives.WriteUInt32BigEndian(s.Body.AsSpan(e.Offset), (uint)m);
        // Like the game (flow_controller func_862): a first gold on a counting mission advances Gold Rush.
        if (m == Medal.Gold && e.Medal != Medal.Gold && MissionCatalog.CountsForGoldRush(e.Code)) Achievements.OnNewGold(s);
    }

    /// <summary>Sets every graded mission to gold. Returns how many changed.</summary>
    public static int SetAllGold(SaveFile s)
    {
        int changed = 0;
        foreach (var mission in Read(s).Where(mission => mission.HasMedal && mission.Medal != Medal.Gold))
        {
            SetMedal(s, mission, Medal.Gold);
            changed++;
        }
        return changed;
    }
}
