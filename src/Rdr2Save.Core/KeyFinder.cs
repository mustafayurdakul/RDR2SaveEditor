using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Rdr2Save.Core;

/// <summary>
/// Finds the save-encryption AES key without hardcoding it. Ciphertext of an all-zero
/// plaintext block repeats thousands of times in every save (ECB mode), so a candidate
/// key is correct iff AES_K(zero block) == that repeated ciphertext block.
/// </summary>
public static class KeyFinder
{
    public static readonly int[] KeySizes = { 32, 16, 24 };

    /// <summary>Most frequent 16-byte block (file-aligned) in the save body — the encrypted zero block.</summary>
    public static byte[] FindZeroBlockCiphertext(ReadOnlySpan<byte> save, int bodyStart = SaveFile.HeaderSize)
    {
        var counts = new Dictionary<UInt128, int>();
        for (int o = bodyStart; o + 16 <= save.Length; o += 16)
        {
            var v = MemoryMarshal.Read<UInt128>(save.Slice(o, 16));
            counts[v] = counts.GetValueOrDefault(v) + 1;
        }
        var best = counts.MaxBy(kv => kv.Value);
        var block = new byte[16];
        MemoryMarshal.Write(block, best.Key);
        return block;
    }

    /// <summary>Scan a buffer at every byte offset for a key that encrypts zeros to <paramref name="target"/>.</summary>
    public static byte[]? Scan(byte[] data, byte[] target, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        byte[]? found = null;
        long done = 0;
        const int chunk = 1 << 20;
        int chunks = (data.Length + chunk - 1) / chunk;

        Parallel.For(0, chunks, new ParallelOptions { CancellationToken = ct }, (ci, state) =>
        {
            using var aes = Aes.Create();
            Span<byte> zero = stackalloc byte[16];
            Span<byte> outp = stackalloc byte[16];
            Span<bool> seen = stackalloc bool[256];
            int start = ci * chunk, end = Math.Min(data.Length, start + chunk);

            for (int o = start; o < end && found == null; o++)
            {
                foreach (int ks in KeySizes)
                {
                    if (o + ks > data.Length || !LooksRandom(data.AsSpan(o, ks), seen)) continue;
                    aes.Key = data.AsSpan(o, ks).ToArray();
                    zero.Clear();
                    aes.EncryptEcb(zero, outp, PaddingMode.None);
                    if (outp.SequenceEqual(target))
                    {
                        found = data.AsSpan(o, ks).ToArray();
                        state.Stop();
                        return;
                    }
                }
            }
            progress?.Report((double)Interlocked.Increment(ref done) / chunks);
        });
        return found;
    }

    // Real AES keys are high-entropy; skipping low-diversity windows cuts the work ~100x.
    static bool LooksRandom(ReadOnlySpan<byte> k, Span<bool> seen)
    {
        seen.Clear();
        int distinct = 0;
        foreach (byte b in k) if (!seen[b]) { seen[b] = true; distinct++; }
        return distinct >= k.Length * 3 / 4;
    }

    public static byte[]? ScanFile(string path, byte[] target, IProgress<double>? p = null, CancellationToken ct = default)
        => Scan(File.ReadAllBytes(path), target, p, ct);

    /// <summary>Fallback for packed executables: scan readable memory of the running game.</summary>
    public static byte[]? ScanProcess(string processName, byte[] target, IProgress<double>? p = null, CancellationToken ct = default)
    {
        var procs = Process.GetProcessesByName(processName);
        int pid;
        try { pid = procs.FirstOrDefault()?.Id ?? throw new InvalidOperationException($"{processName}.exe is not running."); }
        finally { foreach (var pr in procs) pr.Dispose(); }
        IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_INFORMATION | Native.PROCESS_VM_READ, false, pid);
        if (h == IntPtr.Zero) throw new InvalidOperationException("Cannot open game process (try running as administrator).");
        try
        {
            var regions = new List<(long addr, long size)>();
            long a = 0;
            while (Native.VirtualQueryEx(h, (IntPtr)a, out var mbi, (nuint)Marshal.SizeOf<Native.MEMORY_BASIC_INFORMATION>()) != 0)
            {
                long size = (long)mbi.RegionSize;
                // WRITECOPY covers the image's not-yet-written .data section, where an initialized key global would live.
                const uint readableMask = Native.PAGE_READONLY | Native.PAGE_READWRITE | Native.PAGE_WRITECOPY |
                                          Native.PAGE_EXECUTE_READ | Native.PAGE_EXECUTE_READWRITE | Native.PAGE_EXECUTE_WRITECOPY;
                bool readable = mbi.State == Native.MEM_COMMIT && (mbi.Protect & Native.PAGE_GUARD) == 0 && (mbi.Protect & readableMask) != 0;
                if (readable && size <= 512L << 20) regions.Add(((long)mbi.BaseAddress, size));
                a = (long)mbi.BaseAddress + size;
                if (size == 0) break;
            }
            for (int i = 0; i < regions.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var buf = new byte[regions[i].size];
                if (!Native.ReadProcessMemory(h, (IntPtr)regions[i].addr, buf, (IntPtr)buf.Length, out var read)) continue;
                if ((long)read < buf.Length) Array.Resize(ref buf, (int)read);
                var k = Scan(buf, target, null, ct);
                p?.Report((double)(i + 1) / regions.Count);
                if (k != null) return k;
            }
            return null;
        }
        finally { Native.CloseHandle(h); }
    }

    static class Native
    {
        public const uint PROCESS_QUERY_INFORMATION = 0x0400, PROCESS_VM_READ = 0x0010, MEM_COMMIT = 0x1000;
        public const uint PAGE_READONLY = 0x02, PAGE_READWRITE = 0x04, PAGE_WRITECOPY = 0x08, PAGE_EXECUTE_READ = 0x20,
                          PAGE_EXECUTE_READWRITE = 0x40, PAGE_EXECUTE_WRITECOPY = 0x80, PAGE_GUARD = 0x100;

        [StructLayout(LayoutKind.Sequential)]
        public struct MEMORY_BASIC_INFORMATION
        {
            public IntPtr BaseAddress, AllocationBase;
            public uint AllocationProtect;
            public IntPtr RegionSize;
            public uint State, Protect, Type;
        }

        [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] public static extern nuint VirtualQueryEx(IntPtr h, IntPtr addr, out MEMORY_BASIC_INFORMATION mbi, nuint len);
        [DllImport("kernel32.dll")] public static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);
    }
}
