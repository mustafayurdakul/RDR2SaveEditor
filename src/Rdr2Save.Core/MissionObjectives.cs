using System.Buffers.Binary;

namespace Rdr2Save.Core;

internal static partial class MissionObjectives
{
    const uint ChecklistStruct = 0x20F87B1F, NameField = 0xE6E17F14, GoalsField = 0x027D3989;
    const uint HashBlock = 6;   // the PMAP block type that holds hash arrays

    /// <param name="Descriptor">Body offset of the 12-byte array descriptor in the mission's checklist record.</param>
    /// <param name="Block">0-based block holding the completed list, or -1 when the list is empty.</param>
    /// <param name="Start">Byte offset of the completed list inside <paramref name="Block"/>.</param>
    internal sealed record Checklist(int Descriptor, uint[] Required, uint[] Completed, int Block, int Start);

    static readonly Dictionary<uint, uint[]> Lists;

    // Built here, not in a field initializer, because Checklists is declared in another part of this class.
    static MissionObjectives() => Lists = Checklists.ToDictionary(list => Hashing.Joaat(list.Code), list => list.Goals);

    /// <summary>
    /// Whether the game grades this mission. Only these missions have gold objectives (a checklist record in every
    /// save); the rest, such as Strangers and Freaks, are stored as bronze but have no medal to earn.
    /// </summary>
    internal static bool IsGraded(uint mission) => Lists.ContainsKey(mission);

    /// <summary>
    /// The checklists the editor can change safely. A list that is malformed, appears twice, or holds an objective
    /// outside the mission's known list is left out: that mission keeps its checklist untouched and is edited by
    /// medal only.
    /// </summary>
    internal static Dictionary<uint, Checklist> Read(SaveFile save, Pso pso)
    {
        var result = new Dictionary<uint, Checklist>();
        if (HashBlockIndex(pso) < 0 || pso.FindField(ChecklistStruct, NameField) is not { } name ||
            pso.FindField(ChecklistStruct, GoalsField) is not { Type: Pso.TypeArray } goals) return result;

        var seen = new HashSet<uint>();
        foreach (int entry in pso.Instances(ChecklistStruct))
        {
            uint hash = BinaryPrimitives.ReadUInt32BigEndian(save.Body.AsSpan(entry + name.Offset));
            if (!Lists.TryGetValue(hash, out var required)) continue;
            if (!seen.Add(hash))
            {
                result.Remove(hash);   // two records for one mission: edit neither
                continue;
            }
            int descriptor = entry + goals.Offset;
            if (TryReadGoals(save.Body, pso, descriptor, out var completed, out int block, out int start) &&
                completed.Distinct().Count() == completed.Length && completed.All(required.Contains))
                result.Add(hash, new Checklist(descriptor, required, completed, block, start));
        }
        return result;
    }

    // The pointer is 64 bits: the low 20 bits name the block (1-based) and the rest is the byte offset inside it.
    // The game stores the second word little-endian: 01 00 00 00 for offsets 0x1000-0x1FFF.
    static bool TryReadGoals(byte[] body, Pso pso, int descriptor, out uint[] goals, out int block, out int start)
    {
        goals = [];
        block = -1;
        start = 0;
        var array = body.AsSpan(descriptor, 12);
        int count = BinaryPrimitives.ReadUInt16BigEndian(array[8..]);
        if (count == 0) return true;
        uint pointer = BinaryPrimitives.ReadUInt32BigEndian(array);
        long offset = ((long)BinaryPrimitives.ReadUInt32LittleEndian(array[4..]) << 12) | (pointer >> 20);
        int id = (int)(pointer & 0xFFFFF);
        if (id < 1 || id > pso.Blocks.Count || count > BinaryPrimitives.ReadUInt16BigEndian(array[10..])) return false;
        var target = pso.Blocks[id - 1];
        if (target.StructHash != HashBlock || offset % 4 != 0 || offset + count * 4L > target.Length) return false;

        goals = new uint[count];
        for (int i = 0; i < count; i++)
            goals[i] = BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(target.Offset + (int)offset + i * 4));
        block = id - 1;
        start = (int)offset;
        return true;
    }

    // Game saves keep every hash array in a single block; new lists go there as well.
    static int HashBlockIndex(Pso pso)
    {
        for (int i = 0; i < pso.Blocks.Count; i++)
            if (pso.Blocks[i].StructHash == HashBlock) return i;
        return -1;
    }

    /// <summary>
    /// Stores the mission's completed objectives: every objective when <paramref name="selection"/> is null (gold),
    /// otherwise exactly the selection. For gold, a mission without a checklist the editor can read is left alone.
    /// </summary>
    internal static void Write(SaveFile save, MissionEntry mission, IReadOnlyCollection<uint>? selection = null)
    {
        var pso = new Pso(save.Body, save.Sections[0]);
        if (!Read(save, pso).TryGetValue(mission.Hash, out var list))
        {
            if (selection != null) throw new InvalidOperationException("This mission has no editable objectives.");
            return;
        }
        uint[] selected = selection == null ? list.Required : list.Required.Where(selection.Contains).ToArray();
        if (selection != null)
        {
            if (selected.Length != selection.Count)
                throw new ArgumentException("Select each objective at most once and only from this mission.", nameof(selection));
            var original = mission.Objectives.Where(goal => goal.Completed).Select(goal => goal.Id).ToHashSet();
            if (!original.SetEquals(list.Completed))
                throw new InvalidOperationException("The checklist has changed. Read the mission again.");
        }
        if (selected.Length == list.Completed.Length && selected.All(list.Completed.Contains)) return;

        int descriptor = list.Descriptor, id = 0, start = 0;
        int index = HashBlockIndex(pso);
        var block = pso.Blocks[index];
        // The game gives every list its own storage, so a list that ends the block belongs to this mission alone:
        // it is rewritten in place and the block resized to fit. Any other new list goes after the block's end.
        // A list in the middle of the block that is replaced stays there unused until the game next saves.
        bool ownsTail = list.Block == index && list.Start + list.Completed.Length * 4 == block.Length;
        if (selected.Length > 0 || ownsTail)
        {
            start = ownsTail ? list.Start : block.Length;
            int length = start + selected.Length * 4;
            if (length != block.Length)
            {
                var (at, shift) = save.ResizeBlock(index, length);
                if (descriptor >= at) descriptor += shift;
            }
            // Resizing a block moves only what comes after it, so the block itself stays where it was.
            for (int i = 0; i < selected.Length; i++)
                BinaryPrimitives.WriteUInt32BigEndian(save.Body.AsSpan(block.Offset + start + i * 4), selected[i]);
            if (selected.Length > 0) id = index + 1;
            else start = 0;
        }

        // Same encoding as the game, including 12 zero bytes for an empty list.
        var array = save.Body.AsSpan(descriptor, 12);
        BinaryPrimitives.WriteUInt32BigEndian(array, (uint)id | ((uint)start << 20));
        BinaryPrimitives.WriteUInt32LittleEndian(array[4..], (uint)start >> 12);
        ushort count = checked((ushort)selected.Length);
        BinaryPrimitives.WriteUInt16BigEndian(array[8..], count);
        BinaryPrimitives.WriteUInt16BigEndian(array[10..], count);
    }
}
