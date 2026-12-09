using System.Text;

namespace Markt.Core;

/// <summary>
/// A small QR code encoder (byte mode, error correction level M, versions 1 to 10: up to 213 bytes). It exists so the sign-in screen can show a
/// code that a phone scans to open trakt.tv/activate, without any extra package. Follows ISO/IEC 18004; the algorithm is the well-known one
/// (finder/alignment/timing patterns, Reed-Solomon over GF(256), eight masks chosen by penalty score).
/// </summary>
public static class QrCode
{
    private const int MaxVersion = 10;
    // Level M: error-correction codewords per block, and number of blocks, for versions 1..10 (index 0 = version 1).
    private static readonly int[] EccPerBlock = { 10, 16, 26, 18, 24, 16, 18, 22, 22, 26 };
    private static readonly int[] NumBlocks = { 1, 1, 1, 2, 2, 4, 4, 4, 5, 5 };

    /// <summary>Encodes the text as UTF-8; true = dark module. Throws if it does not fit (about 213 bytes).</summary>
    public static bool[,] Encode(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        for (var version = 1; version <= MaxVersion; version++)
        {
            var capacityBits = DataCodewords(version) * 8;
            var countBits = version <= 9 ? 8 : 16;
            var needed = 4 + countBits + data.Length * 8;
            if (needed > capacityBits) continue;

            var bits = new List<bool>();
            Append(bits, 0b0100, 4);
            Append(bits, data.Length, countBits);
            foreach (var b in data) Append(bits, b, 8);
            Append(bits, 0, Math.Min(4, capacityBits - bits.Count));
            while (bits.Count % 8 != 0) bits.Add(false);
            for (var pad = 0xEC; bits.Count < capacityBits; pad ^= 0xEC ^ 0x11) Append(bits, pad, 8);

            var codewords = new byte[bits.Count / 8];
            for (var i = 0; i < bits.Count; i++)
                if (bits[i]) codewords[i >> 3] |= (byte)(0x80 >> (i & 7));
            return Build(version, AddEccAndInterleave(version, codewords));
        }
        throw new ArgumentException("The text is too long for the QR code.", nameof(text));
    }

    private static void Append(List<bool> bits, int value, int count)
    {
        for (var i = count - 1; i >= 0; i--) bits.Add(((value >> i) & 1) != 0);
    }

    private static int RawModules(int version)
    {
        var size = version * 4 + 17;
        var result = size * size - 8 * 8 * 3 - 2 * (size - 16) - 2 * 8 + 0;  // finders+separators, timing; corrected below
        // Use the standard formula instead of the shortcut above.
        result = (16 * version + 128) * version + 64;
        if (version >= 2)
        {
            var align = version / 7 + 2;
            result -= (25 * align - 10) * align - 55;
            if (version >= 7) result -= 36;
        }
        return result;
    }

    private static int DataCodewords(int version) =>
        RawModules(version) / 8 - EccPerBlock[version - 1] * NumBlocks[version - 1];

    // ---------------------------------------------------------------- Reed-Solomon
    private static byte[] AddEccAndInterleave(int version, byte[] data)
    {
        var blocks = NumBlocks[version - 1];
        var ecc = EccPerBlock[version - 1];
        var rawCodewords = RawModules(version) / 8;
        var shortBlocks = blocks - rawCodewords % blocks;
        var shortLength = rawCodewords / blocks - ecc;           // data bytes in a short block

        var divisor = Divisor(ecc);
        var dataBlocks = new List<byte[]>();
        var eccBlocks = new List<byte[]>();
        for (int i = 0, k = 0; i < blocks; i++)
        {
            var length = shortLength + (i < shortBlocks ? 0 : 1);
            var block = new byte[length];
            Array.Copy(data, k, block, 0, length);
            k += length;
            dataBlocks.Add(block);
            eccBlocks.Add(Remainder(block, divisor));
        }

        var result = new List<byte>();
        for (var i = 0; i < shortLength + 1; i++)
            foreach (var block in dataBlocks)
                if (i < block.Length) result.Add(block[i]);
        for (var i = 0; i < ecc; i++)
            foreach (var block in eccBlocks) result.Add(block[i]);
        return result.ToArray();
    }

    private static byte[] Divisor(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        var root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < degree; j++)
            {
                result[j] = Multiply(result[j], root);
                if (j + 1 < degree) result[j] ^= result[j + 1];
            }
            root = Multiply(root, 0x02);
        }
        return result;
    }

    private static byte[] Remainder(byte[] data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (var b in data)
        {
            var factor = b ^ result[0];
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (var i = 0; i < result.Length; i++) result[i] ^= Multiply(divisor[i], factor);
        }
        return result;
    }

    private static byte Multiply(int x, int y)
    {
        var z = 0;
        for (var i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return (byte)z;
    }

    // ---------------------------------------------------------------- the picture
    private static bool[,] Build(int version, byte[] codewords)
    {
        var size = version * 4 + 17;
        var modules = new bool[size, size];
        var isFunction = new bool[size, size];

        void Set(int x, int y, bool dark)
        {
            modules[y, x] = dark;
            isFunction[y, x] = true;
        }

        // timing
        for (var i = 0; i < size; i++)
        {
            Set(6, i, i % 2 == 0);
            Set(i, 6, i % 2 == 0);
        }
        // finders with separators
        void Finder(int cx, int cy)
        {
            for (var dy = -4; dy <= 4; dy++)
                for (var dx = -4; dx <= 4; dx++)
                {
                    var dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    int x = cx + dx, y = cy + dy;
                    if (x >= 0 && x < size && y >= 0 && y < size) Set(x, y, dist != 2 && dist != 4);
                }
        }
        Finder(3, 3);
        Finder(size - 4, 3);
        Finder(3, size - 4);
        // alignment
        var positions = AlignmentPositions(version, size);
        for (var a = 0; a < positions.Length; a++)
            for (var b = 0; b < positions.Length; b++)
            {
                if ((a == 0 && b == 0) || (a == 0 && b == positions.Length - 1) || (a == positions.Length - 1 && b == 0)) continue;
                for (var dy = -2; dy <= 2; dy++)
                    for (var dx = -2; dx <= 2; dx++)
                        Set(positions[a] + dx, positions[b] + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
            }
        // reserve format and version areas (drawn properly later)
        DrawFormat(modules, isFunction, size, 0);
        DrawVersion(modules, isFunction, size, version);

        // data in the zig-zag order
        var bitIndex = 0;
        for (var right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (var vert = 0; vert < size; vert++)
                for (var j = 0; j < 2; j++)
                {
                    var x = right - j;
                    var upward = ((right + 1) & 2) == 0;
                    var y = upward ? size - 1 - vert : vert;
                    if (isFunction[y, x] || bitIndex >= codewords.Length * 8) continue;
                    modules[y, x] = ((codewords[bitIndex >> 3] >> (7 - (bitIndex & 7))) & 1) != 0;
                    bitIndex++;
                }
        }

        // pick the mask with the lowest penalty
        var best = -1;
        var bestPenalty = int.MaxValue;
        for (var mask = 0; mask < 8; mask++)
        {
            ApplyMask(modules, isFunction, size, mask);
            DrawFormat(modules, isFunction, size, mask);
            var penalty = Penalty(modules, size);
            if (penalty < bestPenalty) { best = mask; bestPenalty = penalty; }
            ApplyMask(modules, isFunction, size, mask);              // undo (XOR)
        }
        ApplyMask(modules, isFunction, size, best);
        DrawFormat(modules, isFunction, size, best);
        return modules;
    }

    private static int[] AlignmentPositions(int version, int size)
    {
        if (version == 1) return Array.Empty<int>();
        var count = version / 7 + 2;
        var step = version == 32 ? 26 : (version * 4 + count * 2 + 1) / (count * 2 - 2) * 2;
        var result = new int[count];
        result[0] = 6;
        for (int i = count - 1, pos = size - 7; i >= 1; i--, pos -= step) result[i] = pos;
        return result;
    }

    private static void DrawFormat(bool[,] m, bool[,] f, int size, int mask)
    {
        // error correction level M = 0b00
        var data = (0 << 3) | mask;
        var rem = data;
        for (var i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        var bits = ((data << 10) | rem) ^ 0x5412;
        bool Bit(int i) => ((bits >> i) & 1) != 0;

        void Put(int x, int y, bool dark) { m[y, x] = dark; f[y, x] = true; }
        for (var i = 0; i <= 5; i++) Put(8, i, Bit(i));
        Put(8, 7, Bit(6));
        Put(8, 8, Bit(7));
        Put(7, 8, Bit(8));
        for (var i = 9; i < 15; i++) Put(14 - i, 8, Bit(i));
        for (var i = 0; i < 8; i++) Put(size - 1 - i, 8, Bit(i));
        for (var i = 8; i < 15; i++) Put(8, size - 15 + i, Bit(i));
        Put(8, size - 8, true);                                      // the always-dark module
    }

    private static void DrawVersion(bool[,] m, bool[,] f, int size, int version)
    {
        if (version < 7) return;
        var rem = version;
        for (var i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
        var bits = (version << 12) | rem;
        for (var i = 0; i < 18; i++)
        {
            var dark = ((bits >> i) & 1) != 0;
            var a = size - 11 + i % 3;
            var b = i / 3;
            m[b, a] = dark; f[b, a] = true;
            m[a, b] = dark; f[a, b] = true;
        }
    }

    private static void ApplyMask(bool[,] m, bool[,] f, int size, int mask)
    {
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                if (f[y, x]) continue;
                var invert = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0,
                    5 => x * y % 2 + x * y % 3 == 0,
                    6 => (x * y % 2 + x * y % 3) % 2 == 0,
                    _ => ((x + y) % 2 + x * y % 3) % 2 == 0,
                };
                if (invert) m[y, x] = !m[y, x];
            }
    }

    private static int Penalty(bool[,] m, int size)
    {
        var result = 0;
        // rows and columns: runs of five or more, and the 1:1:3:1:1 pattern
        for (var pass = 0; pass < 2; pass++)
            for (var a = 0; a < size; a++)
            {
                var run = 1;
                var history = new Queue<int>();
                for (var b = 0; b < size; b++)
                {
                    var cur = pass == 0 ? m[a, b] : m[b, a];
                    if (b > 0)
                    {
                        var prev = pass == 0 ? m[a, b - 1] : m[b - 1, a];
                        if (cur == prev) { run++; if (run == 5) result += 3; else if (run > 5) result++; }
                        else run = 1;
                    }
                }
                result += FinderLike(m, size, a, pass) * 40;
            }
        // 2x2 blocks
        for (var y = 0; y < size - 1; y++)
            for (var x = 0; x < size - 1; x++)
                if (m[y, x] == m[y, x + 1] && m[y, x] == m[y + 1, x] && m[y, x] == m[y + 1, x + 1]) result += 3;
        // balance of dark and light
        var dark = 0;
        foreach (var d in m) if (d) dark++;
        var total = size * size;
        var k = (Math.Abs(dark * 20 - total * 10) + total - 1) / total - 1;
        result += Math.Max(0, k) * 10;
        return result;
    }

    private static int FinderLike(bool[,] m, int size, int line, int pass)
    {
        int[] p1 = { 1, 0, 1, 1, 1, 0, 1, 0, 0, 0, 0 };
        int[] p2 = { 0, 0, 0, 0, 1, 0, 1, 1, 1, 0, 1 };
        var count = 0;
        for (var start = 0; start + 11 <= size; start++)
        {
            bool match1 = true, match2 = true;
            for (var i = 0; i < 11; i++)
            {
                var v = (pass == 0 ? m[line, start + i] : m[start + i, line]) ? 1 : 0;
                if (v != p1[i]) match1 = false;
                if (v != p2[i]) match2 = false;
                if (!match1 && !match2) break;
            }
            if (match1) count++;
            if (match2) count++;
        }
        return count;
    }
}
