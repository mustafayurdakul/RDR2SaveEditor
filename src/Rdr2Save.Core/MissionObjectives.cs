using System.Buffers.Binary;

namespace Rdr2Save.Core;

internal static partial class MissionObjectives
{
    const uint ChecklistStruct = 0x20F87B1F, NameField = 0xE6E17F14, GoalsField = 0x027D3989;
    const uint HashBlock = 6;

    internal sealed record Checklist(int Descriptor, int TableOffset, uint[] Required, uint[] Completed);

    // A shared PSIN block gives each repaired list stable storage across later medal edits.
    static (byte[] Bytes, Dictionary<uint, (int Offset, uint[] Goals)> Lists) Table { get; }

    static MissionObjectives() => Table = BuildTable();

    static (byte[], Dictionary<uint, (int, uint[])>) BuildTable()
    {
        var bytes = new byte[Checklists.Sum(list => list.Goals.Length) * 4];
        var lists = new Dictionary<uint, (int, uint[])>();
        int offset = 0;
        foreach (var (code, goals) in Checklists)
        {
            lists.Add(Hashing.Joaat(code), (offset, goals));
            foreach (uint goal in goals)
            {
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), goal);
                offset += 4;
            }
        }
        return (bytes, lists);
    }

    internal static Dictionary<uint, Checklist> Read(SaveFile save, Pso pso)
    {
        var result = new Dictionary<uint, Checklist>();
        if (!pso.Structs.ContainsKey(ChecklistStruct)) return result;
        int name = pso.FieldOffset(ChecklistStruct, NameField);
        int goals = pso.FieldOffset(ChecklistStruct, GoalsField);
        foreach (int entry in pso.Instances(ChecklistStruct))
        {
            uint hash = BinaryPrimitives.ReadUInt32BigEndian(save.Body.AsSpan(entry + name));
            if (!Table.Lists.TryGetValue(hash, out var list)) continue;
            int descriptor = entry + goals;
            var completed = ReadGoals(save.Body, pso, descriptor);
            if (!result.TryAdd(hash, new Checklist(descriptor, list.Offset, list.Goals, completed)))
                throw new InvalidDataException($"Duplicate mission checklist {hash:X8}.");
        }
        return result;
    }

    static uint[] ReadGoals(byte[] body, Pso pso, int descriptor)
    {
        var array = body.AsSpan(descriptor, 12);
        int count = BinaryPrimitives.ReadUInt16BigEndian(array[8..]);
        if (count == 0) return [];
        uint pointer = BinaryPrimitives.ReadUInt32BigEndian(array);
        int blockId = (int)(pointer & 0xFFFFF);
        long offset = ((long)BinaryPrimitives.ReadUInt32BigEndian(array[4..]) << 12) | (pointer >> 20);
        if (blockId < 1 || blockId > pso.Blocks.Count || count > BinaryPrimitives.ReadUInt16BigEndian(array[10..]))
            throw new InvalidDataException("Invalid mission objective array.");
        var block = pso.Blocks[blockId - 1];
        if (block.StructHash != HashBlock || offset + count * 4 > block.Length)
            throw new InvalidDataException("Mission objectives extend beyond their hash block.");

        var goals = new uint[count];
        for (int i = 0; i < count; i++)
            goals[i] = BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(block.Offset + (int)offset + i * 4));
        return goals;
    }

    internal static void Write(SaveFile save, MissionEntry mission, IReadOnlyCollection<uint>? selection = null)
    {
        if (!Table.Lists.ContainsKey(mission.Hash))
        {
            if (selection != null) throw new InvalidOperationException("This mission has no editable objectives.");
            return;
        }
        var pso = new Pso(save.Body, save.Sections[0]);
        if (!Read(save, pso).TryGetValue(mission.Hash, out var list))
            throw new InvalidDataException("The mission's objective list is missing from this save.");
        if (!list.Completed.All(list.Required.Contains))
            throw new InvalidDataException("This mission has an unrecognized objective. Its checklist cannot be replaced.");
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

        int blockId = 0, offset = 0;
        if (selected.Length == list.Required.Length)
        {
            blockId = FindOrAddBlock(save, pso, Table.Bytes);
            offset = list.TableOffset;
        }
        else if (selected.Length > 0)
        {
            // Existing arrays can share a hash block. Give the new selection its own immutable list.
            var bytes = new byte[selected.Length * 4];
            for (int i = 0; i < selected.Length; i++)
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(i * 4), selected[i]);
            blockId = FindOrAddBlock(save, pso, bytes);
        }

        var array = save.Body.AsSpan(list.Descriptor, 12);
        uint pointer = (uint)blockId | ((uint)offset << 20);
        BinaryPrimitives.WriteUInt32BigEndian(array, pointer);
        BinaryPrimitives.WriteUInt32BigEndian(array[4..], (uint)offset >> 12);
        ushort count = checked((ushort)selected.Length);
        BinaryPrimitives.WriteUInt16BigEndian(array[8..], count);
        BinaryPrimitives.WriteUInt16BigEndian(array[10..], count);
    }

    static int FindOrAddBlock(SaveFile save, Pso pso, byte[] bytes)
    {
        for (int i = 0; i < pso.Blocks.Count; i++)
        {
            var block = pso.Blocks[i];
            if (block.StructHash == HashBlock && block.Length == bytes.Length &&
                save.Body.AsSpan(block.Offset, block.Length).SequenceEqual(bytes)) return i + 1;
        }
        return save.AppendCodeBlock(HashBlock, bytes);
    }
}
