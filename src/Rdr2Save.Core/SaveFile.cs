using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Rdr2Save.Core;

/// <summary>
/// RDR2 PC save (SRDR3xxxx).
/// File:  [0x000] BE 4 [0x004] UTF-16LE title (0x100 bytes) [0x104] BE unix time [0x108] 0
///        [0x10C] BE header checksum: JoaatSigned over word-byte-swapped [0x104..0x10C), seeded with
///                JoaatSigned of word-byte-swapped [0..4). The title is NOT covered.
///        [0x110..] AES-256-ECB body
/// Body:  "RSAV" v3, header 0xB0, CODE size, section count, table {sectionId, 0, offset, psoSize}[n]
///        each section: 16-byte name header ("CODE"/"S000"...) + PSO (padded with 'p') + 16-byte trailer
///        ("ENDC" after CODE, "ENDS" after the others)
/// Each PSO ends with a 0x14-byte BE "CHKS" chunk {magic, 0x14, coveredLength, checksum, 0x79707070}:
/// checksum = JoaatSigned(seed 0x3FAC7125) over [PsoOffset, ChksOffset + 0x14) with coveredLength and
/// checksum zeroed. The game rejects a save whose CHKS is stale ("damaged"); <see cref="Serialize"/> recomputes all.
/// Verified on 30 real PC saves (300/300 CHKS, 30/30 headers). Formula source: Weslley08/rdr2-xbox-save-converter.
/// </summary>
public sealed class SaveFile
{
    public const int HeaderSize = 0x110;
    public byte[] Header { get; }
    public byte[] Body { get; private set; }

    SaveFile(byte[] header, byte[] body)
    {
        Header = header;
        Body = body;
    }

    public static SaveFile Load(string path, byte[] key)
    {
        var raw = File.ReadAllBytes(path);
        if (raw.Length < HeaderSize + 16 || (raw.Length - HeaderSize) % 16 != 0) throw new InvalidDataException("Unexpected save size.");
        using var aes = Aes.Create();
        aes.Key = key;
        var body = aes.DecryptEcb(raw.AsSpan(HeaderSize), PaddingMode.None);
        if (!body.AsSpan(0, 4).SequenceEqual("RSAV"u8)) throw new InvalidDataException("Decryption failed (wrong key?).");
        return new SaveFile(raw[..HeaderSize], body);
    }

    public const uint ChksSeed = 0x3FAC7125;

    /// <summary>
    /// Resizes CODE block <paramref name="index"/> (0-based PMAP entry) to <paramref name="newLength"/> bytes, laid
    /// out the way the game writes saves of different sizes: blocks stay 16-byte aligned with 'p' padding, and
    /// everything after the block (later blocks, PMAP, the other sections) moves by the same amount. PSO pointers
    /// name a block and an offset inside it, so they stay valid. Body offsets at or past <c>At</c> move by
    /// <c>Shift</c>. New bytes are 'p' for the caller to fill; when shrinking, the bytes past the new end are dropped.
    /// </summary>
    internal (int At, int Shift) ResizeBlock(int index, int newLength)
    {
        var sections = Sections;
        var code = sections[0];
        int psin = code.PsoOffset;
        int psinSize = BinaryPrimitives.ReadInt32BigEndian(Body.AsSpan(psin + 4));
        int map = checked(psin + psinSize);
        if (code.ChksOffset < 0 || !Body.AsSpan(psin, 4).SequenceEqual("PSIN"u8) ||
            psinSize < 8 || map > code.ChksOffset - 24 || !Body.AsSpan(map, 4).SequenceEqual("PMAP"u8))
            throw new InvalidDataException("Unsupported CODE section layout.");
        int mapSize = BinaryPrimitives.ReadInt32BigEndian(Body.AsSpan(map + 4));
        int count = BinaryPrimitives.ReadUInt16BigEndian(Body.AsSpan(map + 16));
        if ((uint)index >= (uint)count || mapSize != 24 + count * 16 || mapSize > code.ChksOffset - map)
            throw new InvalidDataException("Unsupported CODE block map.");

        static Span<byte> Entry(byte[] body, int map, int i) => body.AsSpan(map + 24 + i * 16, 16);
        int start = BinaryPrimitives.ReadInt32BigEndian(Entry(Body, map, index)[4..]);
        int length = BinaryPrimitives.ReadInt32BigEndian(Entry(Body, map, index)[12..]);
        int end = start + length;
        int next = psinSize;   // where the following block, or the end of PSIN, begins
        for (int i = 0; i < count; i++)
        {
            if (i == index) continue;
            int otherStart = BinaryPrimitives.ReadInt32BigEndian(Entry(Body, map, i)[4..]);
            int otherLength = BinaryPrimitives.ReadInt32BigEndian(Entry(Body, map, i)[12..]);
            if (otherStart >= end) next = Math.Min(next, otherStart);
            else if (otherStart + otherLength > start) throw new InvalidDataException("CODE blocks overlap.");
        }
        if (start < 8 || length < 0 || end > next || newLength < 0)
            throw new InvalidDataException("Unsupported CODE block layout.");

        int newEnd = checked(start + newLength);
        int alignedEnd = (newEnd + 15) & ~15;
        // Only move what the resize needs: never take away padding the block did not use.
        int shift = newLength >= length ? Math.Max(0, alignedEnd - next) : Math.Min(0, alignedEnd - next);
        var body = Body;
        int at = psin + next;
        if (shift != 0)
        {
            if (next % 16 != 0) throw new InvalidDataException("Unsupported CODE block alignment.");
            body = new byte[checked(Body.Length + shift)];
            Body.AsSpan(0, Math.Min(at, at + shift)).CopyTo(body);
            Body.AsSpan(at).CopyTo(body.AsSpan(at + shift));

            map += shift;
            BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(psin + 4), psinSize + shift);
            for (int i = 0; i < count; i++)
            {
                var entry = Entry(body, map, i);
                int blockStart = BinaryPrimitives.ReadInt32BigEndian(entry[4..]);
                if (blockStart >= next) BinaryPrimitives.WriteInt32BigEndian(entry[4..], blockStart + shift);
            }
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(12), code.PsoSize + shift);
            for (int i = 1; i < sections.Count; i++)
                BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0x14 + (i - 1) * 16 + 8), sections[i].Offset + shift);
            int checksum = code.ChksOffset + shift;
            BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(checksum + 8), checksum + Section.ChksSize - psin);
        }
        if (newLength < length) body.AsSpan(psin + newEnd, next + shift - newEnd).Fill((byte)'p');
        else body.AsSpan(psin + end, next + shift - end).Fill((byte)'p');
        BinaryPrimitives.WriteInt32BigEndian(Entry(body, map, index)[12..], newLength);
        Body = body;
        return (at, shift);
    }

    /// <summary>Recomputes every section's CHKS and the header checksum at 0x10C, then encrypts.</summary>
    public byte[] Serialize(byte[] key)
    {
        UpdateChecksums();
        using var aes = Aes.Create();
        aes.Key = key;
        var encryptedBody = aes.EncryptEcb(Body, PaddingMode.None);
        var result = new byte[HeaderSize + encryptedBody.Length];
        Header.CopyTo(result, 0);
        encryptedBody.CopyTo(result, HeaderSize);
        return result;
    }

    /// <summary>
    /// Writes atomically, backing up any existing file to name.YYYYMMDD-HHMMSS.bak first.
    /// Returns the backup path, or null when there was no file to back up.
    /// </summary>
    public string? Save(string path, byte[] key)
    {
        var bytes = Serialize(key);
        string? bak = null;
        if (File.Exists(path))
        {
            var stamp = $"{path}.{DateTime.Now:yyyyMMdd-HHmmss}";
            bak = $"{stamp}.bak";
            for (int i = 1; File.Exists(bak); i++) bak = $"{stamp}-{i}.bak";
            File.Copy(path, bak);
        }
        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
        return bak;
    }

    /// <summary>Reads only the unencrypted header's title; no key needed.</summary>
    public static string PeekTitle(string path)
    {
        using var f = File.OpenRead(path);
        var h = new byte[HeaderSize];
        if (f.Read(h, 0, HeaderSize) != HeaderSize) throw new InvalidDataException("Unexpected save size.");
        return DecodeTitle(h);
    }

    static string DecodeTitle(byte[] header)
    {
        var s = Encoding.Unicode.GetString(header, 4, 0x100);
        int nul = s.IndexOf('\0');
        return nul < 0 ? s : s[..nul];
    }

    public string Title
    {
        get => DecodeTitle(Header);
        set
        {
            var b = Encoding.Unicode.GetBytes(value);
            if (b.Length > 0xFE) throw new ArgumentException("Title too long.");
            Array.Clear(Header, 4, 0x100);
            b.CopyTo(Header, 4);
        }
    }

    public DateTimeOffset Timestamp => DateTimeOffset.FromUnixTimeSeconds(BinaryPrimitives.ReadUInt32BigEndian(Header.AsSpan(0x104)));

    /// <param name="NameHash">Fixed per-section identifier (same in every save); not joaat(Name).</param>
    /// <param name="ChksOffset">Body offset of the trailing CHKS chunk, or -1 if not found.</param>
    public record Section(string Name, uint NameHash, int Offset, int PsoSize, int ChksOffset)
    {
        public const int ChksSize = 0x14;
        public int PsoOffset => Offset + 0x10;
        public int PsoEnd => PsoOffset + PsoSize;
    }

    public void UpdateChecksums()
    {
        foreach (var s in Sections)
        {
            if (s.ChksOffset < 0) throw new InvalidDataException($"Section {s.Name} has no CHKS chunk.");
            int len = s.ChksOffset + Section.ChksSize - s.PsoOffset;
            Body.AsSpan(s.ChksOffset + 8, 8).Clear();
            uint h = Hashing.JoaatSigned(Body.AsSpan(s.PsoOffset, len), ChksSeed);
            BinaryPrimitives.WriteUInt32BigEndian(Body.AsSpan(s.ChksOffset + 8), (uint)len);
            BinaryPrimitives.WriteUInt32BigEndian(Body.AsSpan(s.ChksOffset + 12), h);
        }
        BinaryPrimitives.WriteUInt32BigEndian(Header.AsSpan(0x10C), HeaderChecksum());
    }

    uint HeaderChecksum()
    {
        static byte[] SwapWords(ReadOnlySpan<byte> data)
        {
            var bytes = data.ToArray();
            for (int offset = 0; offset < bytes.Length; offset += 4)
                Array.Reverse(bytes, offset, 4);
            return bytes;
        }

        uint seed = Hashing.JoaatSigned(SwapWords(Header.AsSpan(0, 4)));
        return Hashing.JoaatSigned(SwapWords(Header.AsSpan(0x104, 8)), seed);
    }

    /// <summary>
    /// Names of the parts whose stored checksum is wrong ("header" or a section name). The game refuses such a save
    /// as damaged; saving it with this editor recomputes them. Does not change the save.
    /// </summary>
    public IReadOnlyList<string> BadChecksums()
    {
        var bad = new List<string>();
        foreach (var s in Sections)
        {
            if (s.ChksOffset < 0)
            {
                bad.Add(s.Name);
                continue;
            }
            int len = s.ChksOffset + Section.ChksSize - s.PsoOffset;
            var copy = Body.AsSpan(s.PsoOffset, len).ToArray();
            copy.AsSpan(len - Section.ChksSize + 8, 8).Clear();
            if (BinaryPrimitives.ReadUInt32BigEndian(Body.AsSpan(s.ChksOffset + 8)) != len
                || Hashing.JoaatSigned(copy, ChksSeed) != StoredChecksum(s)) bad.Add(s.Name);
        }
        if (BinaryPrimitives.ReadUInt32BigEndian(Header.AsSpan(0x10C)) != HeaderChecksum()) bad.Insert(0, "header");
        return bad;
    }

    public uint StoredChecksum(Section s) => s.ChksOffset < 0
        ? throw new InvalidDataException($"Section {s.Name} has no CHKS chunk.")
        : BinaryPrimitives.ReadUInt32BigEndian(Body.AsSpan(s.ChksOffset + 12));

    int FindChks(int psoOffset, int psoSize)
    {
        var pso = Body.AsSpan(psoOffset, psoSize);
        int c = pso.LastIndexOf("CHKS"u8);
        // Validate: size field 0x14 and covered length ends exactly at the chunk's end.
        if (c < 0 || c + Section.ChksSize > pso.Length
            || BinaryPrimitives.ReadUInt32BigEndian(pso[(c + 4)..]) != Section.ChksSize
            || BinaryPrimitives.ReadUInt32BigEndian(pso[(c + 8)..]) != c + Section.ChksSize) return -1;
        return psoOffset + c;
    }

    public IReadOnlyList<Section> Sections
    {
        get
        {
            uint ReadWord(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(Body.AsSpan(offset));
            int codeOffset = (int)ReadWord(8);
            int codeSize = (int)ReadWord(12);
            int count = (int)ReadWord(0x10);
            var sections = new List<Section> { new("CODE", 0, codeOffset, codeSize, FindChks(codeOffset + 0x10, codeSize)) };

            for (int i = 0; i < count; i++)
            {
                int entry = 0x14 + i * 16;
                uint nameHash = ReadWord(entry);
                int offset = (int)ReadWord(entry + 8);
                int size = (int)ReadWord(entry + 12);
                string name = Encoding.ASCII.GetString(Body, offset, 4);
                sections.Add(new Section(name, nameHash, offset, size, FindChks(offset + 0x10, size)));
            }
            return sections;
        }
    }
}
