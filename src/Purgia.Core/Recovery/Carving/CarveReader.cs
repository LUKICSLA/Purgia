using System.Buffers.Binary;
using System.Text;
using Purgia.Core.Util;

namespace Purgia.Core.Recovery;

/// <summary>File found by content (deep scan)</summary>
public readonly record struct CarveHit(string Extension, string Kind, long Length);

/// <summary>Random-access reader for carving, cached in 1 MB blocks</summary>
public sealed class CarveReader
{
    private const int BlockSize = 1 << 20;
    private readonly Func<long, int, byte[]> _readAbsolute;
    private readonly long _start;
    private byte[] _block = Array.Empty<byte>();
    private long _blockPos = -1;

    /// <param name="readAbsolute">Reads count bytes at an absolute offset</param>
    /// <param name="start">Candidate start</param>
    /// <param name="limit">Bytes available from start</param>
    public CarveReader(Func<long, int, byte[]> readAbsolute, long start, long limit)
    {
        _readAbsolute = readAbsolute;
        _start = start;
        Limit = Math.Max(0, limit);
    }

    /// <summary>Reader over an in-memory buffer (used by tests)</summary>
    public static CarveReader FromBytes(byte[] data, long start = 0) =>
        new((off, n) =>
        {
            if (off >= data.Length) return Array.Empty<byte>();
            var r = new byte[(int)Math.Min(n, data.Length - off)];
            Array.Copy(data, off, r, 0, r.Length);
            return r;
        }, start, data.Length - start);

    public long Limit { get; }

    private bool Load(long rel)
    {
        long blockRel = rel / BlockSize * BlockSize;
        if (blockRel == _blockPos) return true;
        int n = (int)Math.Min(BlockSize, Limit - blockRel);
        if (n <= 0) return false;
        _block = _readAbsolute(_start + blockRel, n);
        _blockPos = blockRel;
        return true;
    }

    /// <summary>Byte at a position, or -1 past the end</summary>
    public int this[long rel]
    {
        get
        {
            if (rel < 0 || rel >= Limit || !Load(rel)) return -1;
            int i = (int)(rel - _blockPos);
            return i < _block.Length ? _block[i] : -1;
        }
    }

    /// <summary>Fills <paramref name="dst"/>; false if the data ends</summary>
    public bool Read(long rel, Span<byte> dst)
    {
        int done = 0;
        while (done < dst.Length)
        {
            long p = rel + done;
            if (p < 0 || p >= Limit || !Load(p)) return false;
            int i = (int)(p - _blockPos);
            int n = Math.Min(dst.Length - done, _block.Length - i);
            if (n <= 0) return false;
            _block.AsSpan(i, n).CopyTo(dst[done..]);
            done += n;
        }
        return true;
    }

    public byte[] ReadBytes(long rel, int count)
    {
        var b = new byte[count];
        return Read(rel, b) ? b : Array.Empty<byte>();
    }

    public int U16LE(long rel) { Span<byte> b = stackalloc byte[2]; return Read(rel, b) ? BinaryPrimitives.ReadUInt16LittleEndian(b) : -1; }
    public int U16BE(long rel) { Span<byte> b = stackalloc byte[2]; return Read(rel, b) ? BinaryPrimitives.ReadUInt16BigEndian(b) : -1; }
    public long U32LE(long rel) { Span<byte> b = stackalloc byte[4]; return Read(rel, b) ? BinaryPrimitives.ReadUInt32LittleEndian(b) : -1; }
    public long U32BE(long rel) { Span<byte> b = stackalloc byte[4]; return Read(rel, b) ? BinaryPrimitives.ReadUInt32BigEndian(b) : -1; }
    public long U64LE(long rel) { Span<byte> b = stackalloc byte[8]; return Read(rel, b) ? (long)BinaryPrimitives.ReadUInt64LittleEndian(b) : -1; }
    public long U64BE(long rel) { Span<byte> b = stackalloc byte[8]; return Read(rel, b) ? (long)BinaryPrimitives.ReadUInt64BigEndian(b) : -1; }

    /// <summary>CRC-32 of a range, or -1 if the data ends</summary>
    public long Crc32(long pos, long length)
    {
        var crc = new Crc32();
        var buf = new byte[64 * 1024];
        for (long done = 0; done < length;)
        {
            int n = (int)Math.Min(buf.Length, length - done);
            if (!Read(pos + done, buf.AsSpan(0, n))) return -1;
            crc.Add(buf.AsSpan(0, n));
            done += n;
        }
        return crc.Value;
    }

    public string Ascii(long rel, int count)
    {
        var b = ReadBytes(rel, count);
        return b.Length == count ? Encoding.ASCII.GetString(b) : "";
    }

    /// <summary>First <paramref name="pattern"/> in [from, to), or -1</summary>
    public long IndexOf(ReadOnlySpan<byte> pattern, long from, long to)
    {
        to = Math.Min(to, Limit);
        long pos = Math.Max(0, from);
        while (pos < to)
        {
            if (!Load(pos)) return -1;
            int i = (int)(pos - _blockPos);
            // overlap so a pattern across blocks is found
            int avail = (int)Math.Min(_block.Length - i, to - pos);
            if (avail <= 0) return -1;
            int idx = _block.AsSpan(i, avail).IndexOf(pattern);
            if (idx >= 0 && idx + pattern.Length <= avail) return pos + idx;
            long next = pos + avail;
            // boundary: check the overlapping window
            if (next < to)
            {
                long ov = Math.Max(pos, next - pattern.Length + 1);
                var tmp = ReadBytes(ov, (int)Math.Min(pattern.Length * 2 - 2, to - ov));
                int j = tmp.AsSpan().IndexOf(pattern);
                if (j >= 0) return ov + j;
            }
            pos = next;
        }
        return -1;
    }
}
