using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NPlugin.Core.Remote;
using Xunit;

namespace NPlugin.Core.Tests;

public class QrCodeGeneratorTests
{
    [Fact]
    public void Encode_ФормируетМатрицуСКорректнымиПаттернамиИДаннымиДляСсылкиПривязки()
    {
        var payload = "nbim://pair?code=7K4P-9Q2M&device=9f1c2a3b4c5d6e7f8091a2b3c4d5e6f7&machine=BIM-PC-01";
        var matrix = QrCodeGenerator.Encode(payload);
        var size = matrix.GetLength(0);

        Assert.Equal(37, size); // версия 5 (37×37) при уровне M
        AssertFinder(matrix, 0, 0);
        AssertFinder(matrix, size - 7, 0);
        AssertFinder(matrix, 0, size - 7);

        for (var i = 8; i < size - 8; i++)
        {
            Assert.Equal(i % 2 == 0, matrix[6, i]);
            Assert.Equal(i % 2 == 0, matrix[i, 6]);
        }

        var decoded = DecodeAndVerify(matrix);
        Assert.Equal(payload, decoded);
    }

    [Theory]
    [InlineData("nbim://pair?code=ABCD-2345&device=1&machine=PC")]
    [InlineData("https://nbim.example/pair?code=7K4P-9Q2M&device=9f1c2a3b4c5d6e7f8091a2b3c4d5e6f7&machine=WORKSTATION-01")]
    public void Encode_РазныеВерсииПроходятПроверкуРидаСоломонаИВосстанавливаютТекст(string payload)
    {
        var matrix = QrCodeGenerator.Encode(payload);
        Assert.Equal(payload, DecodeAndVerify(matrix));
    }

    private static void AssertFinder(bool[,] m, int left, int top)
    {
        for (var y = 0; y < 7; y++)
            for (var x = 0; x < 7; x++)
            {
                var dist = Math.Max(Math.Abs(x - 3), Math.Abs(y - 3));
                Assert.Equal(dist != 2, m[top + y, left + x]);
            }
    }

    private static string DecodeAndVerify(bool[,] m)
    {
        var size = m.GetLength(0);
        var version = (size - 17) / 4;

        // Читаем формат из верхнего левого угла: биты 0..5 -> (8,0..5), 6 -> (8,7), 7 -> (8,8), 8 -> (7,8), 9..14 -> (5..0,8)
        var formatBits = 0;
        for (var i = 0; i <= 5; i++) formatBits |= (m[i, 8] ? 1 : 0) << i;
        formatBits |= (m[7, 8] ? 1 : 0) << 6;
        formatBits |= (m[8, 8] ? 1 : 0) << 7;
        formatBits |= (m[8, 7] ? 1 : 0) << 8;
        for (var i = 9; i < 15; i++) formatBits |= (m[8, 14 - i] ? 1 : 0) << i;

        var unmaskedFormat = formatBits ^ 0x5412;
        var mask = (unmaskedFormat >> 10) & 7;
        Assert.InRange(mask, 0, 7);

        var func = BuildFunctionMap(size, version);
        var bits = new List<int>();
        var upward = true;
        for (var right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (var vert = 0; vert < size; vert++)
            {
                var y = upward ? size - 1 - vert : vert;
                for (var dx = 0; dx < 2; dx++)
                {
                    var x = right - dx;
                    if (func[y, x]) continue;
                    var value = m[y, x] ^ MaskBit(mask, x, y);
                    bits.Add(value ? 1 : 0);
                }
            }
            upward = !upward;
        }

        var codewords = new List<byte>();
        for (var i = 0; i + 8 <= bits.Count; i += 8)
        {
            var b = 0;
            for (var j = 0; j < 8; j++) b = (b << 1) | bits[i + j];
            codewords.Add((byte)b);
        }

        // Проверяем синдромы Рида–Соломона для каждого блока
        var ecLen = EcLenFor(version);
        var g1Blocks = G1For(version);
        var g2Blocks = G2For(version);
        var totalBlocks = g1Blocks + g2Blocks;
        var totalData = codewords.Count - ecLen * totalBlocks;
        var g1Len = (totalData - g2Blocks) / totalBlocks;
        var blockLengths = Enumerable.Range(0, totalBlocks)
            .Select(i => g1Len + (i >= g1Blocks ? 1 : 0))
            .ToArray();
        var blocks = Enumerable.Range(0, totalBlocks).Select(_ => new List<byte>()).ToArray();

        var streamIndex = 0;
        for (var col = 0; col <= g1Len; col++)
            for (var i = 0; i < totalBlocks; i++)
                if (col < blockLengths[i])
                    blocks[i].Add(codewords[streamIndex++]);

        var eccStart = streamIndex;
        for (var i = 0; i < totalBlocks; i++)
        {
            var full = new List<byte>(blocks[i]);
            for (var c = 0; c < ecLen; c++)
                full.Add(codewords[eccStart + c * totalBlocks + i]);
            Assert.Equal(0, RsSyndromes(full.ToArray(), ecLen));
        }

        var dataBytes = blocks.SelectMany(b => b).ToArray();
        var bitPos = 0;
        int ReadBits(int count)
        {
            var v = 0;
            for (var i = 0; i < count; i++)
            {
                v = (v << 1) | ((dataBytes[bitPos / 8] >> (7 - bitPos % 8)) & 1);
                bitPos++;
            }
            return v;
        }

        Assert.Equal(0b0100, ReadBits(4));
        var length = ReadBits(version <= 9 ? 8 : 16);
        var payload = new byte[length];
        for (var i = 0; i < length; i++) payload[i] = (byte)ReadBits(8);
        return Encoding.UTF8.GetString(payload);
    }

    private static int RsSyndromes(byte[] full, int ecLen)
    {
        var nonZero = 0;
        var x = 1;
        for (var i = 0; i < ecLen; i++)
        {
            var sum = 0;
            foreach (var b in full)
                sum = GfMul(sum, x) ^ b;
            if (sum != 0) nonZero++;
            x = GfMul(x, 2);
        }
        return nonZero;
    }

    private static int GfMul(int a, int b)
    {
        var result = 0;
        while (b > 0)
        {
            if ((b & 1) != 0) result ^= a;
            a <<= 1;
            if ((a & 0x100) != 0) a ^= 0x11D;
            b >>= 1;
        }
        return result;
    }

    private static bool MaskBit(int mask, int x, int y) => mask switch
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

    private static bool[,] BuildFunctionMap(int size, int version)
    {
        var f = new bool[size, size];
        void MarkRect(int x0, int y0, int x1, int y1)
        {
            for (var y = Math.Max(0, y0); y <= Math.Min(size - 1, y1); y++)
                for (var x = Math.Max(0, x0); x <= Math.Min(size - 1, x1); x++)
                    f[y, x] = true;
        }

        MarkRect(0, 0, 8, 8);
        MarkRect(size - 8, 0, size - 1, 8);
        MarkRect(0, size - 8, 8, size - 1);
        for (var i = 8; i < size - 8; i++) { f[6, i] = true; f[i, 6] = true; }

        var aligns = version switch
        {
            2 => new[] { 6, 18 },
            3 => new[] { 6, 22 },
            4 => new[] { 6, 26 },
            5 => new[] { 6, 30 },
            6 => new[] { 6, 34 },
            7 => new[] { 6, 22, 38 },
            _ => new int[0],
        };
        foreach (var y in aligns)
            foreach (var x in aligns)
            {
                if ((x == 6 && y == 6) || (x == 6 && y == size - 7) || (x == size - 7 && y == 6)) continue;
                MarkRect(x - 2, y - 2, x + 2, y + 2);
            }
        return f;
    }

    private static int EcLenFor(int v) => new[] { 0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 28 }[v];
    private static int G1For(int v) => new[] { 0, 1, 1, 1, 2, 2, 4, 4, 2, 3, 4 }[v];
    private static int G2For(int v) => new[] { 0, 0, 0, 0, 0, 0, 0, 0, 2, 2, 1 }[v];
}
