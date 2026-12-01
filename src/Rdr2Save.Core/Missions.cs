using System.Buffers.Binary;

namespace Rdr2Save.Core;

/// <summary>
/// Stored mission result. 3/4/5 confirmed against the in-game Progress menu (bronze/silver/gold).
/// 2 = completed, no medal (bounties, camp item requests, Arcadia for Amateurs). Missions without gold objectives are
/// stored as 3 but have no medal; see <see cref="MissionEntry.HasMedal"/>. The scripts write 0 only to undo the
/// Special Edition job CABR01 when that edition is gone; 1 was never seen.
/// </summary>
public enum Medal { Value0 = 0, Value1 = 1, NoMedal = 2, Bronze = 3, Silver = 4, Gold = 5 }

public sealed record MissionObjective(uint Id, string Label, bool Completed);

/// <param name="Offset">Body offset of the medal when read. Saving an objective list can move it.</param>
public sealed record MissionEntry(int Index, int Offset, uint Hash, Medal Medal, uint Timestamp)
{
    public MissionInfo? Info => MissionCatalog.Find(Hash);
    public string Code => Info?.Code ?? $"{Hash:X8}";
    public string Title => Info?.Title ?? $"Unknown mission ({Hash:X8})";
    public int GroupOrder => MissionCatalog.GroupOrder(Info);
    public string GroupName => MissionCatalog.GroupName(GroupOrder);
    /// <summary>
    /// A medal the game awards and the editor can change: bronze, silver or gold on a mission with gold objectives.
    /// The game stores Strangers and Freaks, some side missions and Lost and Not Quite Found as bronze too, but in
    /// every save it wrote they stay bronze (even in a 100% save), so they count as completed without a medal.
    /// </summary>
    public bool HasMedal => (Medal is Medal.Bronze or Medal.Silver or Medal.Gold) && MissionObjectives.IsGraded(Hash);
    public IReadOnlyList<MissionObjective> Objectives { get; internal init; } = [];
    public bool NeedsGoldObjectives => Objectives.Any(goal => !goal.Completed);
    public bool NeedsGold => HasMedal && (Medal != Medal.Gold || NeedsGoldObjectives);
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

        var objectives = MissionObjectives.Read(s, pso);
        return pso.Instances(EntryStruct).Select((offset, index) =>
        {
            uint hash = ReadWord(offset + name);
            return new MissionEntry(index, offset + medal, hash, (Medal)ReadWord(offset + medal), ReadWord(offset + timestamp))
            {
                Objectives = objectives.TryGetValue(hash, out var checklist)
                    ? checklist.Required.Select(id => new MissionObjective(id, MissionObjectives.Labels[id], checklist.Completed.Contains(id))).ToArray()
                    : [],
            };
        }).ToList();
    }

    public static void SetMedal(SaveFile s, MissionEntry e, Medal m)
    {
        if (m is not (Medal.Bronze or Medal.Silver or Medal.Gold)) throw new ArgumentOutOfRangeException(nameof(m), "Medal must be bronze, silver or gold.");
        Locate(s, e);   // a stale entry fails here, before anything is written
        if (m == Medal.Gold) MissionObjectives.Write(s, e);
        WriteMedal(s, e, m);
    }

    public static Medal GradeObjectives(int completed, int total)
    {
        if (total <= 0 || completed < 0 || completed > total) throw new ArgumentOutOfRangeException();
        if (completed == total) return Medal.Gold;
        return 2L * completed >= total ? Medal.Silver : Medal.Bronze;
    }

    public static void SetObjectives(SaveFile save, MissionEntry mission, IReadOnlyCollection<uint> selected)
    {
        Locate(save, mission);   // a stale entry fails here, before anything is written
        if (mission.Objectives.Count == 0) throw new InvalidOperationException("This mission has no editable objectives.");
        var medal = GradeObjectives(selected.Count, mission.Objectives.Count);
        MissionObjectives.Write(save, mission, selected);
        WriteMedal(save, mission, medal);
    }

    /// <summary>
    /// The entry's current medal offset. Storing an objective list can grow the save and move the mission records,
    /// so an entry read earlier is found again by its index instead of trusting <see cref="MissionEntry.Offset"/>.
    /// </summary>
    static int Locate(SaveFile s, MissionEntry e)
    {
        if (!e.HasMedal) throw new InvalidOperationException($"{e.Title} has no medal to change.");
        var missions = Read(s);
        if (e.Index >= missions.Count || missions[e.Index] is not { } current || current.Hash != e.Hash || current.Medal != e.Medal)
            throw new InvalidOperationException("Mission entry is stale; read the missions again.");
        return current.Offset;
    }

    static void WriteMedal(SaveFile s, MissionEntry e, Medal m)
    {
        BinaryPrimitives.WriteUInt32BigEndian(s.Body.AsSpan(Locate(s, e)), (uint)m);
        // Like the game (flow_controller func_862): a first gold on a counting mission advances Gold Rush.
        if (m == Medal.Gold && e.Medal != Medal.Gold && MissionCatalog.CountsForGoldRush(e.Code)) Achievements.OnNewGold(s);
    }

    /// <summary>Sets every graded mission to gold. Returns how many changed.</summary>
    public static int SetAllGold(SaveFile s)
    {
        int changed = 0;
        foreach (var mission in Read(s).Where(mission => mission.NeedsGold))
        {
            SetMedal(s, mission, Medal.Gold);
            changed++;
        }
        return changed;
    }
}
