using System.Buffers.Binary;
using System.Text;

namespace Rdr2Save.Core;

/// <summary>
/// Minimal reader for a section's RAGE PSO (big-endian): chunks PSIN (data), PMAP (blocks of struct
/// instances, offsets relative to PSIN), PSCH (schema: struct hash -> length + fields). All offsets
/// exposed here are absolute offsets into <see cref="SaveFile.Body"/>.
/// </summary>
public sealed class Pso
{
    public record Block(uint StructHash, int Offset, int Length);
    /// <param name="Type">0x05 s32, 0x07 float, 0x0C embedded struct (<paramref name="Ref"/> = its hash), 0x0D array, ...</param>
    public record Field(uint Hash, byte Type, int Offset, uint Ref);
    public const byte TypeInt = 0x05, TypeStruct = 0x0C, TypeArray = 0x0D;
    public record Struct(uint Hash, int Length, IReadOnlyList<Field> Fields);

    public IReadOnlyList<Block> Blocks { get; }
    public IReadOnlyDictionary<uint, Struct> Structs { get; }

    public Pso(byte[] body, SaveFile.Section section)
    {
        var blocks = new List<Block>();
        var structs = new Dictionary<uint, Struct>();
        int dataOffset = -1;
        int end = section.ChksOffset >= 0 ? section.ChksOffset : section.PsoEnd;

        for (int offset = section.PsoOffset; offset <= end - 8;)
        {
            string magic = Encoding.ASCII.GetString(body, offset, 4);
            int size = (int)BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(offset + 4));
            if (size < 8 || size > end - offset)
                throw new InvalidDataException($"Bad PSO chunk {magic} in {section.Name}.");

            var chunk = body.AsSpan(offset, size);
            switch (magic)
            {
                case "PSIN":
                    dataOffset = offset;
                    break;
                case "PMAP":
                    if (dataOffset < 0) throw new InvalidDataException($"PMAP before PSIN in {section.Name}.");
                    ReadBlocks(chunk, dataOffset, blocks);
                    break;
                case "PSCH":
                    ReadSchema(chunk, structs);
                    break;
            }
            offset += size;
        }

        Blocks = blocks;
        Structs = structs;
    }

    static void ReadBlocks(ReadOnlySpan<byte> chunk, int dataOffset, List<Block> blocks)
    {
        int count = BinaryPrimitives.ReadUInt16BigEndian(chunk[16..]);
        for (int i = 0; i < count; i++)
        {
            var entry = chunk.Slice(24 + i * 16, 16);
            uint hash = BinaryPrimitives.ReadUInt32BigEndian(entry);
            int relativeOffset = BinaryPrimitives.ReadInt32BigEndian(entry[4..]);
            int length = BinaryPrimitives.ReadInt32BigEndian(entry[12..]);
            blocks.Add(new Block(hash, dataOffset + relativeOffset, length));
        }
    }

    static void ReadSchema(ReadOnlySpan<byte> chunk, Dictionary<uint, Struct> structs)
    {
        int count = BinaryPrimitives.ReadInt32BigEndian(chunk[8..]);
        for (int i = 0; i < count; i++)
        {
            var entry = chunk.Slice(12 + i * 8, 8);
            uint hash = BinaryPrimitives.ReadUInt32BigEndian(entry);
            int definitionOffset = BinaryPrimitives.ReadInt32BigEndian(entry[4..]);
            var definition = chunk[definitionOffset..];
            uint header = BinaryPrimitives.ReadUInt32BigEndian(definition);
            if (header >> 24 != 0) continue; // Enum definitions have no struct fields.

            int length = BinaryPrimitives.ReadInt32BigEndian(definition[4..]);
            int fieldCount = (int)(header & 0xFFFF);
            var fields = new List<Field>();
            for (int index = 0; index < fieldCount; index++)
            {
                var field = definition.Slice(12 + index * 12, 12);
                uint name = BinaryPrimitives.ReadUInt32BigEndian(field);
                // Large structs store offset bits 16 and 17 in the subtype byte.
                int offset = BinaryPrimitives.ReadUInt16BigEndian(field[6..]) | ((field[5] >> 6) << 16);
                uint reference = BinaryPrimitives.ReadUInt32BigEndian(field[8..]);
                fields.Add(new Field(name, field[4], offset, reference));
            }
            structs[hash] = new Struct(hash, length, fields);
        }
    }

    /// <summary>Body offsets of every instance of <paramref name="structHash"/>.</summary>
    public IEnumerable<int> Instances(uint structHash)
    {
        if (!Structs.TryGetValue(structHash, out var schema) || schema.Length <= 0) yield break;
        foreach (var block in Blocks.Where(block => block.StructHash == structHash))
        {
            int count = block.Length / schema.Length;
            for (int index = 0; index < count; index++)
                yield return checked(block.Offset + index * schema.Length);
        }
    }

    public int FieldOffset(uint structHash, uint fieldHash) =>
        FindField(structHash, fieldHash)?.Offset
            ?? throw new InvalidDataException($"Field {fieldHash:X8} not found in struct {structHash:X8}.");

    public Field? FindField(uint structHash, uint fieldHash) =>
        Structs.TryGetValue(structHash, out var st) ? st.Fields.FirstOrDefault(f => f.Hash == fieldHash) : null;

    /// <summary>
    /// Body offset of a value reached through embedded structs, e.g. [outer, inner] = the field "inner" of the
    /// struct stored in field "outer" of the top-level struct that has it. Null if the path or its last field's
    /// type does not match, or the top-level struct is not exactly one instance.
    /// </summary>
    public int? Locate(byte leafType, params uint[] path) =>
        Walk(leafType, path) is var (offset, _, size) && size >= 4 ? offset : null;   // the leaves used are 4-byte s32/float

    /// <summary>Like <see cref="Locate"/>, for a path that ends in an embedded struct; also returns that struct.</summary>
    public (int Offset, Struct Struct)? LocateStruct(params uint[] path) =>
        Walk(TypeStruct, path) is var (offset, st, size) && Structs.TryGetValue(st, out var s) && s.Length <= size ? (offset, s) : null;

    /// <returns>Body offset, the last field's Ref, and how many bytes of the top-level instance are left from there.</returns>
    (int Offset, uint Ref, int Room)? Walk(byte leafType, uint[] path)
    {
        if (path.Length == 0) return null;
        byte TypeAt(int i) => i == path.Length - 1 ? leafType : TypeStruct;
        var roots = Structs.Values.Where(schema => schema.Fields.Any(field => field.Hash == path[0] && field.Type == TypeAt(0))).ToList();
        if (roots.Count != 1) return null;
        var instances = Instances(roots[0].Hash).ToList();
        if (instances.Count != 1) return null;
        int relativeOffset = 0;
        uint structHash = roots[0].Hash;
        for (int i = 0; i < path.Length; i++)
        {
            if (FindField(structHash, path[i]) is not { } field || field.Type != TypeAt(i)) return null;
            relativeOffset += field.Offset;
            structHash = field.Ref;
        }
        return relativeOffset >= 0 && relativeOffset < roots[0].Length ? (instances[0] + relativeOffset, structHash, roots[0].Length - relativeOffset) : null;
    }
}
