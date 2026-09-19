using System.Text;
using TeachingStudio.Core.Text;

namespace TeachingStudio.Tests;

public static class QrCodeTests
{
    [Test]
    public static void ErrorCorrectionMatchesThePublishedExample()
    {
        // "HELLO WORLD", 1-M: the worked example found in most QR tutorials.
        byte[] data = [32, 91, 11, 120, 209, 114, 220, 77, 67, 64, 236, 17, 236, 17, 236, 17];
        Check.Sequence<byte>([196, 35, 39, 119, 235, 215, 231, 226, 93, 23], QrCode.ReedSolomonRemainder(data, QrCode.ReedSolomonDivisor(10)));
    }

    [Test]
    public static void EveryVersionReadsBack()
    {
        var seen = new HashSet<int>();
        for (var length = 1; length <= QrCode.MaxBytes; length += length < 60 ? 1 : 7)
        {
            var text = string.Concat(Enumerable.Range(0, length).Select(i => (char)('!' + (i * 7 + length) % 90)));
            var code = QrCode.TryMake(text) ?? throw new CheckFailed($"{length} bytes: no code");
            seen.Add(code.Version);
            Check.Equal(text, QrReader.Read(code), $"{length} bytes, version {code.Version}");
        }
        Check.Sequence(Enumerable.Range(1, 20), seen.Order());
    }

    [Test]
    public static void LinksAndGeorgianReadBack()
    {
        foreach (var text in new[] { "https://meet.google.com/abc-defg-hij", "https://example.com/?q=გამარჯობა", "გაკვეთილი 7" })
            Check.Equal(text, QrReader.Read(QrCode.TryMake(text)!));
    }

    [Test]
    public static void EmptyAndTooLongGiveNothing()
    {
        Check.That(QrCode.TryMake("") is null, "an empty text made a code");
        Check.That(QrCode.TryMake(new string('a', QrCode.MaxBytes)) is not null, "the longest text made no code");
        Check.That(QrCode.TryMake(new string('a', QrCode.MaxBytes + 1)) is null, "a text that is too long made a code");
    }
}

/// <summary>
/// Reads a QR code from its squares alone, step by step as the standard describes it for readers, sharing nothing with
/// the code that makes them. Any error in one square fails the check bytes.
/// </summary>
internal static class QrReader
{
    // Level M: check bytes per block, and (blocks, data bytes) of the two groups of blocks (ISO/IEC 18004, table 9).
    private static readonly (int Ecc, int Blocks1, int Data1, int Blocks2, int Data2)[] LevelM =
    [
        (10, 1, 16, 0, 0), (16, 1, 28, 0, 0), (26, 1, 44, 0, 0), (18, 2, 32, 0, 0), (24, 2, 43, 0, 0),
        (16, 4, 27, 0, 0), (18, 4, 31, 0, 0), (22, 2, 38, 2, 39), (22, 3, 36, 2, 37), (26, 4, 43, 1, 44),
        (30, 1, 50, 4, 51), (22, 6, 36, 2, 37), (22, 8, 37, 1, 38), (24, 4, 40, 5, 41), (24, 5, 41, 5, 42),
        (28, 7, 45, 3, 46), (28, 10, 46, 1, 47), (26, 9, 43, 4, 44), (26, 3, 44, 11, 45), (26, 3, 41, 13, 42),
    ];
    private static readonly int[][] Alignment =
    [
        [], [6, 18], [6, 22], [6, 26], [6, 30], [6, 34], [6, 22, 38], [6, 24, 42], [6, 26, 46], [6, 28, 50],
        [6, 30, 54], [6, 32, 58], [6, 34, 62], [6, 26, 46, 66], [6, 26, 48, 70], [6, 26, 50, 74], [6, 30, 54, 78],
        [6, 30, 56, 82], [6, 30, 58, 86], [6, 34, 62, 90],
    ];
    // The 8 format codes of level M with the mask 0 to 7 (table C.1).
    private static readonly int[] Formats = [0x5412, 0x5125, 0x5E7C, 0x5B4B, 0x45F9, 0x40CE, 0x4F97, 0x4AA0];

    public static string Read(QrCode code)
    {
        var n = code.Size;
        var version = (n - 17) / 4;
        bool At(int row, int col) => code[col, row];

        var format = 0;
        (int, int)[] places = [(8, 0), (8, 1), (8, 2), (8, 3), (8, 4), (8, 5), (8, 7), (8, 8), (7, 8), (5, 8), (4, 8), (3, 8), (2, 8), (1, 8), (0, 8)];
        foreach (var (row, col) in places) format = format << 1 | (At(row, col) ? 1 : 0);
        var mask = Array.IndexOf(Formats, format);
        Check.That(mask >= 0, $"the format {format:X4} is none of level M");
        var second = 0;
        for (var i = 0; i < 7; i++) second = second << 1 | (At(n - 1 - i, 8) ? 1 : 0);
        for (var i = 0; i < 8; i++) second = second << 1 | (At(8, n - 8 + i) ? 1 : 0);
        Check.Equal(format, second, "the two copies of the format");
        Check.That(At(n - 8, 8), "the dark square is light");

        bool Reserved(int r, int c)
        {
            if ((r < 9 && c < 9) || (r < 9 && c >= n - 8) || (r >= n - 8 && c < 9) || r == 6 || c == 6) return true;
            if (version >= 7 && ((r < 6 && c >= n - 11) || (c < 6 && r >= n - 11))) return true;
            var a = Alignment[version - 1];
            foreach (var y in a)
                foreach (var x in a)
                {
                    if ((y == 6 && (x == 6 || x == a[^1])) || (x == 6 && y == a[^1])) continue;
                    if (Math.Abs(r - y) <= 2 && Math.Abs(c - x) <= 2) return true;
                }
            return false;
        }

        bool Flip(int i, int j) => mask switch
        {
            0 => (i + j) % 2 == 0, 1 => i % 2 == 0, 2 => j % 3 == 0, 3 => (i + j) % 3 == 0, 4 => (i / 2 + j / 3) % 2 == 0,
            5 => i * j % 2 + i * j % 3 == 0, 6 => (i * j % 2 + i * j % 3) % 2 == 0, _ => ((i + j) % 2 + i * j % 3) % 2 == 0,
        };

        var bits = new List<int>();
        var up = true;
        for (var col = n - 1; col > 0; col -= 2)
        {
            if (col == 6) col--;
            for (var k = 0; k < n; k++)
            {
                var row = up ? n - 1 - k : k;
                foreach (var c in new[] { col, col - 1 })
                    if (!Reserved(row, c)) bits.Add(At(row, c) ^ Flip(row, c) ? 1 : 0);
            }
            up = !up;
        }
        var words = bits.Chunk(8).Where(b => b.Length == 8).Select(b => (byte)b.Aggregate(0, (v, bit) => v << 1 | bit)).ToArray();

        var (ecc, blocks1, data1, blocks2, data2) = LevelM[version - 1];
        Check.Equal(blocks1 * (data1 + ecc) + blocks2 * (data2 + ecc), words.Length, "bytes in the code");
        var sizes = Enumerable.Repeat(data1, blocks1).Concat(Enumerable.Repeat(data2, blocks2)).ToArray();
        var parts = sizes.Select(_ => new List<byte>()).ToArray();
        var at = 0;
        for (var i = 0; i < Math.Max(data1, data2); i++)
            for (var b = 0; b < sizes.Length; b++) if (i < sizes[b]) parts[b].Add(words[at++]);
        for (var i = 0; i < ecc; i++)
            for (var b = 0; b < sizes.Length; b++) parts[b].Add(words[at++]);

        // Every block is a multiple of the generator: it is zero at each of its roots.
        foreach (var part in parts)
            for (var root = 0; root < ecc; root++)
                Check.Equal(0, part.Aggregate(0, (value, word) => Times(value, Power(root)) ^ word), "check bytes");

        var data = parts.SelectMany((p, b) => p.Take(sizes[b])).ToArray();
        var stream = data.SelectMany(d => Enumerable.Range(0, 8).Select(i => d >> (7 - i) & 1)).ToArray();
        int Take(ref int from, int count)
        {
            var value = 0;
            for (var i = 0; i < count; i++) value = value << 1 | stream[from++];
            return value;
        }
        var p0 = 0;
        Check.Equal(4, Take(ref p0, 4), "mode");
        var length = Take(ref p0, version < 10 ? 8 : 16);
        var text = new byte[length];
        for (var i = 0; i < length; i++) text[i] = (byte)Take(ref p0, 8);
        return Encoding.UTF8.GetString(text);
    }

    private static int Power(int exponent)
    {
        var value = 1;
        for (var i = 0; i < exponent; i++) value = Times(value, 2);
        return value;
    }

    private static int Times(int a, int b)
    {
        var result = 0;
        for (; b > 0; b >>= 1)
        {
            if ((b & 1) != 0) result ^= a;
            a <<= 1;
            if (a > 255) a ^= 0x11D;
        }
        return result;
    }
}
