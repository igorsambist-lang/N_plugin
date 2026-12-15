using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NPlugin.Core.Remote;

/// <summary>
/// Автономный генератор QR Code (ISO/IEC 18004, байтовый режим, уровень коррекции M, версии 1–10).
/// Не требует внешних библиотек и подходит для ссылок привязки nbim://pair?…
/// </summary>
public static class QrCodeGenerator
{
    private static readonly int[] EcPerBlockM = { 0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 28 };
    private static readonly int[] DataCodewordsM = { 0, 16, 28, 44, 64, 86, 108, 124, 154, 182, 206 };
    private static readonly int[] Group1BlocksM = { 0, 1, 1, 1, 2, 2, 4, 4, 2, 3, 4 };
    private static readonly int[] Group2BlocksM = { 0, 0, 0, 0, 0, 0, 0, 0, 2, 2, 1 };
    private static readonly int[][] AlignmentPositions =
    {
        new int[0],
        new int[0],
        new[] { 6, 18 },
        new[] { 6, 22 },
        new[] { 6, 26 },
        new[] { 6, 30 },
        new[] { 6, 34 },
        new[] { 6, 22, 38 },
        new[] { 6, 24, 42 },
        new[] { 6, 26, 46 },
        new[] { 6, 28, 50 },
    };

    private static readonly byte[] GfExp = new byte[512];
    private static readonly byte[] GfLog = new byte[256];

    static QrCodeGenerator()
    {
        var x = 1;
        for (var i = 0; i < 255; i++)
        {
            GfExp[i] = (byte)x;
            GfLog[x] = (byte)i;
            x <<= 1;
            if ((x & 0x100) != 0)
                x ^= 0x11D;
        }

        for (var i = 255; i < 512; i++)
            GfExp[i] = GfExp[i - 255];
    }

    public static bool[,] Encode(string text)
    {
        var payload = Encoding.UTF8.GetBytes(text ?? "");
        var version = 0;
        for (var v = 1; v <= 10; v++)
        {
            var countBits = v <= 9 ? 8 : 16;
            var neededBits = 4 + countBits + payload.Length * 8;
            if (neededBits <= DataCodewordsM[v] * 8)
            {
                version = v;
                break;
            }
        }

        if (version == 0)
            throw new ArgumentException("QR payload is too long (max 206 bytes at ECC level M).", nameof(text));

        var dataCodewords = EncodeDataCodewords(payload, version);
        var allCodewords = InterleaveWithEcc(dataCodewords, version);
        var size = 17 + 4 * version;
        var modules = new bool[size, size];
        var isFunction = new bool[size, size];

        DrawFunctionPatterns(modules, isFunction, version);

        var dataBits = new List<int>();
        foreach (var b in allCodewords)
            for (var bit = 7; bit >= 0; bit--)
                dataBits.Add((b >> bit) & 1);

        PlaceDataBits(modules, isFunction, dataBits);

        var bestMask = 0;
        var bestPenalty = int.MaxValue;
        bool[,] bestModules = null;
        for (var mask = 0; mask < 8; mask++)
        {
            var candidate = (bool[,])modules.Clone();
            ApplyMask(candidate, isFunction, mask);
            DrawFormatInfo(candidate, isFunction, mask);
            var penalty = ComputePenalty(candidate);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMask = mask;
                bestModules = candidate;
            }
        }

        return bestModules;
    }

    private static List<byte> EncodeDataCodewords(byte[] payload, int version)
    {
        var capacity = DataCodewordsM[version];
        var bits = new List<int>();
        AppendBits(bits, 0b0100, 4);
        AppendBits(bits, payload.Length, version <= 9 ? 8 : 16);
        foreach (var b in payload)
            AppendBits(bits, b, 8);

        var terminator = Math.Min(4, capacity * 8 - bits.Count);
        AppendBits(bits, 0, terminator);
        while (bits.Count % 8 != 0)
            bits.Add(0);

        var result = new List<byte>();
        for (var i = 0; i < bits.Count; i += 8)
        {
            var value = 0;
            for (var j = 0; j < 8; j++)
                value = (value << 1) | bits[i + j];
            result.Add((byte)value);
        }

        var pad = 0xEC;
        while (result.Count < capacity)
        {
            result.Add((byte)pad);
            pad ^= 0xEC ^ 0x11;
        }

        return result;
    }

    private static byte[] InterleaveWithEcc(List<byte> data, int version)
    {
        var ecLen = EcPerBlockM[version];
        var g1Count = Group1BlocksM[version];
        var g2Count = Group2BlocksM[version];
        var g1DataLen = g1Count > 0 ? (data.Count - g2Count) / (g1Count + g2Count) : 0;
        var blocks = new List<byte[]>();
        var eccs = new List<byte[]>();
        var offset = 0;

        for (var i = 0; i < g1Count + g2Count; i++)
        {
            var len = g1DataLen + (i >= g1Count ? 1 : 0);
            var block = data.Skip(offset).Take(len).ToArray();
            offset += len;
            blocks.Add(block);
            eccs.Add(ReedSolomonRemainder(block, ecLen));
        }

        var result = new List<byte>();
        for (var col = 0; col <= g1DataLen; col++)
            foreach (var block in blocks)
                if (col < block.Length)
                    result.Add(block[col]);

        for (var col = 0; col < ecLen; col++)
            foreach (var ecc in eccs)
                result.Add(ecc[col]);

        return result.ToArray();
    }

    private static byte[] ReedSolomonRemainder(byte[] data, int degree)
    {
        var generator = new byte[degree + 1];
        generator[0] = 1;
        var root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = i + 1; j > 0; j--)
                generator[j] = (byte)(generator[j] ^ GfMultiply(generator[j - 1], (byte)root));
            root = GfExp[i + 1];
        }

        var remainder = new byte[degree];
        foreach (var b in data)
        {
            var factor = (byte)(b ^ remainder[0]);
            Array.Copy(remainder, 1, remainder, 0, degree - 1);
            remainder[degree - 1] = 0;
            for (var j = 0; j < degree; j++)
                remainder[j] ^= GfMultiply(generator[j + 1], factor);
        }

        return remainder;
    }

    private static byte GfMultiply(int x, int y) =>
        x == 0 || y == 0 ? (byte)0 : GfExp[GfLog[x] + GfLog[y]];

    private static void DrawFunctionPatterns(bool[,] m, bool[,] func, int version)
    {
        var size = m.GetLength(0);
        DrawFinder(m, func, 3, 3);
        DrawFinder(m, func, size - 4, 3);
        DrawFinder(m, func, 3, size - 4);

        for (var i = 8; i < size - 8; i++)
        {
            var dark = i % 2 == 0;
            SetFunction(m, func, 6, i, dark);
            SetFunction(m, func, i, 6, dark);
        }

        foreach (var y in AlignmentPositions[version])
            foreach (var x in AlignmentPositions[version])
            {
                if ((x == 6 && y == 6) || (x == 6 && y == size - 7) || (x == size - 7 && y == 6))
                    continue;
                DrawAlignment(m, func, x, y);
            }

        ReserveFormatAreas(m, func);
        if (version >= 7)
            DrawVersionInfo(m, func, version);
    }

    private static void DrawFinder(bool[,] m, bool[,] func, int cx, int cy)
    {
        for (var dy = -4; dy <= 4; dy++)
            for (var dx = -4; dx <= 4; dx++)
            {
                var dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                SetFunction(m, func, cx + dx, cy + dy, dist != 2 && dist != 4);
            }
    }

    private static void DrawAlignment(bool[,] m, bool[,] func, int cx, int cy)
    {
        for (var dy = -2; dy <= 2; dy++)
            for (var dx = -2; dx <= 2; dx++)
                SetFunction(m, func, cx + dx, cy + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
    }

    private static void ReserveFormatAreas(bool[,] m, bool[,] func)
    {
        var size = m.GetLength(0);
        for (var i = 0; i <= 8; i++)
        {
            if (i != 6)
            {
                SetFunction(m, func, 8, i, false);
                SetFunction(m, func, i, 8, false);
            }
            if (i < 8)
            {
                SetFunction(m, func, size - 1 - i, 8, false);
                SetFunction(m, func, 8, size - 1 - i, false);
            }
        }
        SetFunction(m, func, 8, size - 8, true);
    }

    private static void DrawVersionInfo(bool[,] m, bool[,] func, int version)
    {
        var rem = version;
        for (var i = 0; i < 12; i++)
            rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
        var bits = (version << 12) | rem;
        var size = m.GetLength(0);
        for (var i = 0; i < 18; i++)
        {
            var bit = ((bits >> i) & 1) != 0;
            var a = size - 11 + i % 3;
            var b = i / 3;
            SetFunction(m, func, a, b, bit);
            SetFunction(m, func, b, a, bit);
        }
    }

    private static void PlaceDataBits(bool[,] m, bool[,] func, List<int> bits)
    {
        var size = m.GetLength(0);
        var bitIndex = 0;
        var upward = true;
        for (var right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6)
                right = 5;

            for (var vert = 0; vert < size; vert++)
            {
                var y = upward ? size - 1 - vert : vert;
                for (var dx = 0; dx < 2; dx++)
                {
                    var x = right - dx;
                    if (func[y, x])
                        continue;
                    m[y, x] = bitIndex < bits.Count && bits[bitIndex] == 1;
                    bitIndex++;
                }
            }
            upward = !upward;
        }
    }

    private static void ApplyMask(bool[,] m, bool[,] func, int mask)
    {
        var size = m.GetLength(0);
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                if (func[y, x])
                    continue;
                var invert = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0,
                    5 => (x * y) % 2 + (x * y) % 3 == 0,
                    6 => ((x * y) % 2 + (x * y) % 3) % 2 == 0,
                    7 => ((x + y) % 2 + (x * y) % 3) % 2 == 0,
                    _ => false,
                };
                if (invert)
                    m[y, x] = !m[y, x];
            }
    }

    private static void DrawFormatInfo(bool[,] m, bool[,] func, int mask)
    {
        var size = m.GetLength(0);
        var data = mask; // ECC level M = 00
        var rem = data;
        for (var i = 0; i < 10; i++)
            rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        var bits = ((data << 10) | rem) ^ 0x5412;

        for (var i = 0; i <= 5; i++)
            SetFunction(m, func, 8, i, GetBit(bits, i));
        SetFunction(m, func, 8, 7, GetBit(bits, 6));
        SetFunction(m, func, 8, 8, GetBit(bits, 7));
        SetFunction(m, func, 7, 8, GetBit(bits, 8));
        for (var i = 9; i < 15; i++)
            SetFunction(m, func, 14 - i, 8, GetBit(bits, i));

        for (var i = 0; i < 8; i++)
            SetFunction(m, func, size - 1 - i, 8, GetBit(bits, i));
        for (var i = 8; i < 15; i++)
            SetFunction(m, func, 8, size - 15 + i, GetBit(bits, i));
        SetFunction(m, func, 8, size - 8, true);
    }

    private static int ComputePenalty(bool[,] m)
    {
        var size = m.GetLength(0);
        var penalty = 0;

        for (var y = 0; y < size; y++)
        {
            var runColor = m[y, 0];
            var runLen = 1;
            for (var x = 1; x < size; x++)
            {
                if (m[y, x] == runColor) runLen++;
                else
                {
                    if (runLen >= 5) penalty += 3 + (runLen - 5);
                    runColor = m[y, x];
                    runLen = 1;
                }
            }
            if (runLen >= 5) penalty += 3 + (runLen - 5);
        }

        for (var x = 0; x < size; x++)
        {
            var runColor = m[0, x];
            var runLen = 1;
            for (var y = 1; y < size; y++)
            {
                if (m[y, x] == runColor) runLen++;
                else
                {
                    if (runLen >= 5) penalty += 3 + (runLen - 5);
                    runColor = m[y, x];
                    runLen = 1;
                }
            }
            if (runLen >= 5) penalty += 3 + (runLen - 5);
        }

        for (var y = 0; y < size - 1; y++)
            for (var x = 0; x < size - 1; x++)
            {
                var c = m[y, x];
                if (m[y, x + 1] == c && m[y + 1, x] == c && m[y + 1, x + 1] == c)
                    penalty += 3;
            }

        var dark = m.Cast<bool>().Count(v => v);
        var total = size * size;
        penalty += Math.Abs(dark * 20 - total * 10) / total * 10;
        return penalty;
    }

    private static void SetFunction(bool[,] m, bool[,] func, int x, int y, bool dark)
    {
        if (x < 0 || y < 0 || x >= m.GetLength(0) || y >= m.GetLength(1))
            return;
        m[y, x] = dark;
        func[y, x] = true;
    }

    private static bool GetBit(int value, int index) => ((value >> index) & 1) != 0;

    private static void AppendBits(List<int> bits, int value, int count)
    {
        for (var i = count - 1; i >= 0; i--)
            bits.Add((value >> i) & 1);
    }
}
