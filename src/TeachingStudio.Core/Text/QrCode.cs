using System.Text;

namespace TeachingStudio.Core.Text;

/// <summary>
/// Makes a QR code (ISO/IEC 18004) of a text, so students can open a link with their phone. Bytes in UTF-8, error
/// correction M (a video call blurs small squares), and the smallest of the versions 1 to 20 that holds it.
/// </summary>
public sealed class QrCode
{
    private const int MaxVersion = 20;
    // Error correction level M, by version (index 0 is not used).
    private static readonly int[] EccPerBlock = [0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26];
    private static readonly int[] Blocks = [0, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16];

    private readonly bool[,] _dark;
    /// <summary>Squares with a fixed job (finders, timing, format): data and masks leave them alone.</summary>
    private readonly bool[,] _fixed;

    private QrCode(int version)
    {
        Version = version;
        Size = version * 4 + 17;
        _dark = new bool[Size, Size];
        _fixed = new bool[Size, Size];
    }

    public int Version { get; }
    /// <summary>Squares per side, without the white border a reader needs (four squares).</summary>
    public int Size { get; }
    public int Mask { get; private set; }
    public bool this[int x, int y] => _dark[y, x];

    /// <summary>The longest text that fits, in UTF-8 bytes.</summary>
    public static int MaxBytes => Capacity(MaxVersion);

    /// <summary>The code of a text, or null when the text is empty or too long.</summary>
    public static QrCode? TryMake(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length == 0) return null;
        for (var version = 1; version <= MaxVersion; version++)
            if (bytes.Length <= Capacity(version)) return Make(version, bytes);
        return null;
    }

    private static int Capacity(int version) => DataCodewords(version) - (version < 10 ? 2 : 3); // mode, length, and what they round up to

    private static QrCode Make(int version, byte[] bytes)
    {
        var code = new QrCode(version);
        code.DrawFixed();
        code.DrawData(Interleave(version, Encode(version, bytes)));
        code.ChooseMask();
        return code;
    }

    // ------------------------------------------------------------------ data

    /// <summary>Squares that carry data and error correction.</summary>
    private static int RawModules(int version)
    {
        var modules = (16 * version + 128) * version + 64;
        if (version >= 2)
        {
            var align = version / 7 + 2;
            modules -= (25 * align - 10) * align - 55;
            if (version >= 7) modules -= 36;
        }
        return modules;
    }

    private static int DataCodewords(int version) => RawModules(version) / 8 - EccPerBlock[version] * Blocks[version];

    private static byte[] Encode(int version, byte[] bytes)
    {
        var bits = new List<bool>();
        Add(0b0100, 4); // bytes
        Add(bytes.Length, version < 10 ? 8 : 16);
        foreach (var b in bytes) Add(b, 8);
        var capacity = DataCodewords(version) * 8;
        Add(0, Math.Min(4, capacity - bits.Count));
        Add(0, (8 - bits.Count % 8) % 8);
        for (var pad = 0xEC; bits.Count < capacity; pad ^= 0xEC ^ 0x11) Add(pad, 8);

        var result = new byte[bits.Count / 8];
        for (var i = 0; i < bits.Count; i++) if (bits[i]) result[i / 8] |= (byte)(0x80 >> (i % 8));
        return result;

        void Add(int value, int count)
        {
            for (var i = count - 1; i >= 0; i--) bits.Add(((value >> i) & 1) != 0);
        }
    }

    /// <summary>Splits the data into blocks, adds each one's error correction, and takes them turn by turn.</summary>
    private static byte[] Interleave(int version, byte[] data)
    {
        int blocks = Blocks[version], ecc = EccPerBlock[version], raw = RawModules(version) / 8;
        var shortBlocks = blocks - raw % blocks;
        var shortLength = raw / blocks - ecc;
        var divisor = ReedSolomonDivisor(ecc);
        var parts = new List<(byte[] Data, byte[] Ecc)>();
        for (int i = 0, at = 0; i < blocks; i++)
        {
            var length = shortLength + (i < shortBlocks ? 0 : 1);
            var part = data[at..(at + length)];
            at += length;
            parts.Add((part, ReedSolomonRemainder(part, divisor)));
        }
        var result = new List<byte>(raw);
        for (var i = 0; i <= shortLength; i++)
            foreach (var part in parts) if (i < part.Data.Length) result.Add(part.Data[i]);
        for (var i = 0; i < ecc; i++)
            foreach (var part in parts) result.Add(part.Ecc[i]);
        return [.. result];
    }

    /// <summary>The generator polynomial of a degree, without its leading 1.</summary>
    internal static byte[] ReedSolomonDivisor(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        var root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < degree; j++)
            {
                result[j] = Multiply(result[j], (byte)root);
                if (j + 1 < degree) result[j] ^= result[j + 1];
            }
            root = Multiply((byte)root, 2);
        }
        return result;
    }

    internal static byte[] ReedSolomonRemainder(byte[] data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (var b in data)
        {
            var factor = (byte)(b ^ result[0]);
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (var i = 0; i < result.Length; i++) result[i] ^= Multiply(divisor[i], factor);
        }
        return result;
    }

    /// <summary>Multiplication in GF(2^8) with the polynomial 0x11D.</summary>
    private static byte Multiply(byte x, byte y)
    {
        var z = 0;
        for (var i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return (byte)z;
    }

    // ------------------------------------------------------------------ drawing

    private void Set(int x, int y, bool dark)
    {
        _dark[y, x] = dark;
        _fixed[y, x] = true;
    }

    private void DrawFixed()
    {
        for (var i = 0; i < Size; i++)
        {
            Set(6, i, i % 2 == 0);
            Set(i, 6, i % 2 == 0);
        }
        DrawFinder(3, 3);
        DrawFinder(Size - 4, 3);
        DrawFinder(3, Size - 4);
        var align = AlignmentPositions();
        for (var i = 0; i < align.Length; i++)
            for (var j = 0; j < align.Length; j++)
            {
                var corner = (i == 0 && j == 0) || (i == 0 && j == align.Length - 1) || (i == align.Length - 1 && j == 0);
                if (corner) continue; // a finder is there
                for (var dy = -2; dy <= 2; dy++)
                    for (var dx = -2; dx <= 2; dx++)
                        Set(align[i] + dx, align[j] + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
            }
        DrawFormat(0); // keeps the place; the real one comes with the mask
        DrawVersion();
    }

    private void DrawFinder(int cx, int cy)
    {
        for (var dy = -4; dy <= 4; dy++)
            for (var dx = -4; dx <= 4; dx++)
            {
                int x = cx + dx, y = cy + dy;
                if (x < 0 || y < 0 || x >= Size || y >= Size) continue;
                var ring = Math.Max(Math.Abs(dx), Math.Abs(dy));
                Set(x, y, ring != 2 && ring != 4);
            }
    }

    private int[] AlignmentPositions()
    {
        if (Version == 1) return [];
        var count = Version / 7 + 2;
        var step = (Version * 8 + count * 3 + 5) / (count * 4 - 4) * 2;
        var result = new int[count];
        result[0] = 6;
        for (int i = count - 1, at = Size - 7; i >= 1; i--, at -= step) result[i] = at;
        return result;
    }

    /// <summary>Error correction level and mask, twice, with their own error correction.</summary>
    private void DrawFormat(int mask)
    {
        var data = (0b00 << 3) | mask; // level M is 00
        var rest = data;
        for (var i = 0; i < 10; i++) rest = (rest << 1) ^ ((rest >> 9) * 0x537);
        var bits = ((data << 10) | rest) ^ 0x5412;

        for (var i = 0; i <= 5; i++) Set(8, i, Bit(bits, i));
        Set(8, 7, Bit(bits, 6));
        Set(8, 8, Bit(bits, 7));
        Set(7, 8, Bit(bits, 8));
        for (var i = 9; i < 15; i++) Set(14 - i, 8, Bit(bits, i));

        for (var i = 0; i < 8; i++) Set(Size - 1 - i, 8, Bit(bits, i));
        for (var i = 8; i < 15; i++) Set(8, Size - 15 + i, Bit(bits, i));
        Set(8, Size - 8, true);
    }

    private void DrawVersion()
    {
        if (Version < 7) return;
        var rest = Version;
        for (var i = 0; i < 12; i++) rest = (rest << 1) ^ ((rest >> 11) * 0x1F25);
        var bits = (Version << 12) | rest;
        for (var i = 0; i < 18; i++)
        {
            int a = Size - 11 + i % 3, b = i / 3;
            Set(a, b, Bit(bits, i));
            Set(b, a, Bit(bits, i));
        }
    }

    private static bool Bit(int value, int i) => ((value >> i) & 1) != 0;

    /// <summary>In columns of two from the bottom right, up and down in turn.</summary>
    private void DrawData(byte[] data)
    {
        var i = 0;
        for (var right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (var step = 0; step < Size; step++)
                for (var j = 0; j < 2; j++)
                {
                    var x = right - j;
                    var upward = ((right + 1) & 2) == 0;
                    var y = upward ? Size - 1 - step : step;
                    if (_fixed[y, x] || i >= data.Length * 8) continue;
                    _dark[y, x] = Bit(data[i >> 3], 7 - (i & 7));
                    i++;
                }
        }
    }

    private void ChooseMask()
    {
        var best = int.MaxValue;
        for (var mask = 0; mask < 8; mask++)
        {
            ApplyMask(mask);
            DrawFormat(mask);
            var penalty = Penalty();
            if (penalty < best) (best, Mask) = (penalty, mask);
            ApplyMask(mask); // the same again takes it off
        }
        ApplyMask(Mask);
        DrawFormat(Mask);
    }

    private void ApplyMask(int mask)
    {
        for (var y = 0; y < Size; y++)
            for (var x = 0; x < Size; x++)
            {
                if (_fixed[y, x]) continue;
                _dark[y, x] ^= mask switch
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
            }
    }

    /// <summary>How hard the code is to read: long runs, blocks, things that look like a finder, too much of one colour.</summary>
    private int Penalty()
    {
        var penalty = 0;
        var dark = 0;
        for (var a = 0; a < Size; a++)
        {
            penalty += Line(i => _dark[a, i]) + Line(i => _dark[i, a]);
            for (var b = 0; b < Size; b++)
            {
                if (_dark[a, b]) dark++;
                if (a + 1 < Size && b + 1 < Size && _dark[a, b] == _dark[a, b + 1] && _dark[a, b] == _dark[a + 1, b] && _dark[a, b] == _dark[a + 1, b + 1])
                    penalty += 3;
            }
        }
        var total = Size * Size;
        return penalty + (int)(Math.Abs(dark * 20L - total * 10L) / total) * 10;

        int Line(Func<int, bool> at)
        {
            int sum = 0, run = 0;
            var last = false;
            for (var i = 0; i < Size; i++)
            {
                var now = at(i);
                run = i > 0 && now == last ? run + 1 : 1;
                last = now;
                if (run == 5) sum += 3;
                else if (run > 5) sum++;
                if (i >= 10 && (Looks(i - 10, 0b10111010000) || Looks(i - 10, 0b00001011101))) sum += 40;
            }
            return sum;

            bool Looks(int start, int pattern)
            {
                for (var k = 0; k < 11; k++) if (at(start + k) != Bit(pattern, 10 - k)) return false;
                return true;
            }
        }
    }
}
