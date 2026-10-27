using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace TeachingStudio.Engine;

/// <summary>
/// Turns captured pictures (RGB, 32 bits) into what video encoders work with (NV12, BT.709 as in all HD video). Windows
/// can do this too, but takes two processor cores for a moving Full HD picture; this takes a small part of one.
/// </summary>
internal static unsafe class Nv12
{
    // Y = 16 + 0.1826 R + 0.6142 G + 0.0620 B and so on, in 1/256 (colour, averaged over four pixels) and 1/128 (light).
    private const int YB = 8, YG = 79, YR = 23, UB = 112, UG = -86, UR = -26, VB = -10, VG = -102, VR = 112;

    public static int Size(int width, int height) => width * height * 3 / 2;

    /// <param name="rgb">Blue, green, red and a byte that does not count; rows from the top.</param>
    /// <param name="width">Even.</param>
    /// <param name="height">Even.</param>
    /// <param name="target">Gets <see cref="Size"/> bytes.</param>
    public static void FromRgb(byte[] rgb, int width, int height, byte[] target)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rgb.Length, width * height * 4);
        ArgumentOutOfRangeException.ThrowIfLessThan(target.Length, Size(width, height));
        fixed (byte* from = rgb, to = target)
        {
            for (var y = 0; y < height; y += 2)
            {
                var top = from + y * width * 4;
                var bottom = top + width * 4;
                Light(top, to + y * width, width);
                Light(bottom, to + (y + 1) * width, width);
                Colour(top, bottom, to + (height + y / 2) * width, width);
            }
        }
    }

    private static void Light(byte* from, byte* to, int width)
    {
        var x = 0;
        if (Avx2.IsSupported)
        {
            var weights = Vector256.Create(YB | YG << 8 | YR << 16).AsSByte();
            var ones = Vector256.Create((short)1);
            var half = Vector256.Create((short)(16 * 128 + 64));
            var order = Vector256.Create(0, 4, 1, 5, 2, 6, 3, 7);
            for (; x + 32 <= width; x += 32)
            {
                var a = Four(from + x * 4, weights, ones);
                var b = Four(from + x * 4 + 32, weights, ones);
                var c = Four(from + x * 4 + 64, weights, ones);
                var d = Four(from + x * 4 + 96, weights, ones);
                var ab = Avx2.ShiftRightLogical(Avx2.Add(Avx2.PackSignedSaturate(a, b), half).AsUInt16(), 7).AsInt16();
                var cd = Avx2.ShiftRightLogical(Avx2.Add(Avx2.PackSignedSaturate(c, d), half).AsUInt16(), 7).AsInt16();
                Avx.Store(to + x, Avx2.PermuteVar8x32(Avx2.PackUnsignedSaturate(ab, cd).AsInt32(), order).AsByte());
            }
        }
        for (; x < width; x++)
        {
            var p = from + x * 4;
            to[x] = (byte)((p[0] * YB + p[1] * YG + p[2] * YR + 16 * 128 + 64) >> 7);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> Four(byte* from, Vector256<sbyte> weights, Vector256<short> ones) =>
        Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(Avx.LoadVector256(from), weights), ones);

    /// <summary>One pair of colour values for every four pixels.</summary>
    private static void Colour(byte* top, byte* bottom, byte* to, int width)
    {
        var x = 0;
        if (Avx2.IsSupported)
        {
            var u = Vector256.Create(UB | (UG & 0xFF) << 8 | (UR & 0xFF) << 16).AsSByte();
            var v = Vector256.Create((VB & 0xFF) | (VG & 0xFF) << 8 | VR << 16).AsSByte();
            var ones = Vector256.Create((short)1);
            var middle = Vector256.Create(128 * 256 + 128);
            for (; x + 16 <= width; x += 16)
            {
                var a = Avx2.Average(Avx.LoadVector256(top + x * 4), Avx.LoadVector256(bottom + x * 4));
                var b = Avx2.Average(Avx.LoadVector256(top + x * 4 + 32), Avx.LoadVector256(bottom + x * 4 + 32));
                // The two neighbours of each pair side by side, then averaged: eight pixels of 32 bits, in pairs of four.
                var even = Avx.Shuffle(a.AsSingle(), b.AsSingle(), 0b10_00_10_00).AsByte();
                var odd = Avx.Shuffle(a.AsSingle(), b.AsSingle(), 0b11_01_11_01).AsByte();
                var mean = Avx2.Average(even, odd);
                var us = Avx2.ShiftRightArithmetic(Avx2.Add(Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(mean, u), ones), middle), 8);
                var vs = Avx2.ShiftRightArithmetic(Avx2.Add(Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(mean, v), ones), middle), 8);
                var pairs = Avx2.Or(us, Avx2.ShiftLeftLogical(vs, 16)).AsInt16();                 // u, v as 16 bits
                var bytes = Avx2.PackUnsignedSaturate(pairs, pairs).AsInt64();                     // per half: 4 pairs, twice
                var line = Avx2.Permute4x64(bytes, 0b11_01_10_00).AsInt32();                       // the halves together
                // Shuffle took two pixels of a, then two of b, in each half: put them back in order.
                Sse2.Store(to + x, Vector128.Shuffle(line.GetLower().AsInt16(), Vector128.Create((short)0, 1, 4, 5, 2, 3, 6, 7)).AsByte());
            }
        }
        for (; x + 1 < width; x += 2)
        {
            int Mean(int c) => (Half(top[x * 4 + c], bottom[x * 4 + c]) + Half(top[x * 4 + 4 + c], bottom[x * 4 + 4 + c]) + 1) >> 1;
            var (b, g, r) = (Mean(0), Mean(1), Mean(2));
            to[x] = (byte)((b * UB + g * UG + r * UR + 128 * 256 + 128) >> 8);
            to[x + 1] = (byte)((b * VB + g * VG + r * VR + 128 * 256 + 128) >> 8);
        }
    }

    private static int Half(int a, int b) => (a + b + 1) >> 1;
}
