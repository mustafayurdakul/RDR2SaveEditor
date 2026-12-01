using System.Buffers.Binary;

namespace Rdr2Save.Core;

/// <summary>
/// Progress of the game's own achievement goals ("challenges"): CODE section, struct 2439CA20 {score: s32,
/// name 371C022C: joaat(goal)}, e.g. ACH_GOLDRUSH 10. The scripts advance a goal with
/// STATS::CHAL_ADD_GOAL_PROGRESS_INT(SP_ACHIEVEMENTS, goal, n) (flow_controller func_380 / func_737).
/// A goal only has an entry once it has made progress; entries are never added here.
/// </summary>
public static class Achievements
{
    const uint GoalStruct = 0x2439CA20, NameField = 0x371C022C;
    static readonly uint ScoreField = Hashing.Joaat("score");

    /// <summary>"Gold Rush": gold medals in 70 missions. Advanced by 1 when a counting mission first gets gold.</summary>
    public static readonly uint GoldRush = Hashing.Joaat("ACH_GOLDRUSH");
    public const int GoldRushGoal = 70;

    /// <summary>Body offset of a goal's progress, or null if the save has no entry for it.</summary>
    public static int? Offset(SaveFile s, uint goal)
    {
        var pso = new Pso(s.Body, s.Sections[0]);
        if (pso.FindField(GoalStruct, NameField) is not { } name || pso.FindField(GoalStruct, ScoreField) is not { } score) return null;
        var hits = pso.Instances(GoalStruct)
            .Where(o => BinaryPrimitives.ReadUInt32BigEndian(s.Body.AsSpan(o + name.Offset)) == goal).ToList();
        return hits.Count == 1 ? hits[0] + score.Offset : null;
    }

    public static int? Get(SaveFile s, uint goal) =>
        Offset(s, goal) is int o ? BinaryPrimitives.ReadInt32BigEndian(s.Body.AsSpan(o)) : null;

    /// <summary>
    /// What the game does when a counting mission first gets gold: Gold Rush + 1, at most the goal (70) and, since the
    /// editor can also take a gold away and give it back, at most the number of counting missions that now have gold.
    /// </summary>
    internal static void OnNewGold(SaveFile s)
    {
        if (Offset(s, GoldRush) is not int o) return;
        int now = BinaryPrimitives.ReadInt32BigEndian(s.Body.AsSpan(o));
        int golds = Missions.Read(s).Count(m => m.HasMedal && m.Medal == Medal.Gold && MissionCatalog.CountsForGoldRush(m.Code));
        int next = Math.Min(Math.Min(now + 1, GoldRushGoal), golds);
        if (next > now) BinaryPrimitives.WriteInt32BigEndian(s.Body.AsSpan(o), next);
    }
}
