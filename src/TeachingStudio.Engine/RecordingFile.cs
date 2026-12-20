using System.Buffers.Binary;
using System.Text;

namespace TeachingStudio.Engine;

/// <summary>
/// A recording is written in pieces, each with its own index, so that it can be played up to the last piece when the
/// computer or the program stops in the middle. Not every program for cutting videos can open such a file, so at the end it
/// becomes an ordinary MP4 file, in no time whatever its length: the pictures and the sound stay where they are, one index
/// for all of them is added, and what was the beginning of the pieces is declared to be part of the pictures.
/// </summary>
public static class RecordingFile
{
    /// <summary>
    /// Makes an ordinary MP4 file of one in pieces, also of one that breaks off. Returns its length: zero when there is
    /// nothing in it, null when it is an ordinary one already. If the computer stops meanwhile, the file is still the one in
    /// pieces.
    /// </summary>
    public static TimeSpan? Complete(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, 1 << 16);
        long beginning = -1, at = 0;
        byte[] index = [];
        var tracks = new Dictionary<uint, Track>();
        while (at + 8 <= file.Length)
        {
            var (type, size) = Header(file, at);
            if (size < 8 || (type != "mdat" && at + size > file.Length)) break; // it breaks off here
            if (type == "moov" && beginning < 0)
            {
                index = Read(file, at, size);
                if (Inside(index, 8).All(b => b.Type != "mvex")) return null;
                beginning = at;
                foreach (var track in Inside(index, 8).Where(b => b.Type == "trak").Select(b => new Track(index, b))) tracks[track.Id] = track;
            }
            else if (type == "moof" && beginning >= 0)
            {
                AddPiece(Read(file, at, size), at, file.Length, tracks);
            }
            at += size;
        }
        var filled = tracks.Values.Where(t => t.Sizes.Count > 0).ToList();
        if (filled.Count == 0) return TimeSpan.Zero;

        var end = file.Length;
        var whole = Whole(index, filled, out var length);
        file.Position = end;
        file.Write(whole);
        file.Flush(flushToDisk: true);

        // Everything from the first index up to the new one is now one box of pictures and sound.
        var cover = new byte[16];
        BinaryPrimitives.WriteUInt32BigEndian(cover, 1);
        "mdat"u8.CopyTo(cover.AsSpan(4));
        BinaryPrimitives.WriteInt64BigEndian(cover.AsSpan(8), end - beginning);
        file.Position = beginning;
        file.Write(cover);
        file.Flush(flushToDisk: true);
        return length;
    }

    // ------------------------------------------------------------------ reading

    private readonly record struct Part(string Type, int At, int Size, int Start);

    /// <summary>What the file says about one picture track or sound track.</summary>
    private sealed class Track
    {
        public Track(byte[] index, Part part)
        {
            At = part;
            var header = Find(index, part, "tkhd");
            Id = U32(index, header.Start + (index[header.Start] == 1 ? 20 : 12));
            var media = Find(index, Find(index, part, "mdia"), "mdhd");
            Scale = U32(index, media.Start + (index[media.Start] == 1 ? 20 : 12));
            foreach (var defaults in Inside(index, 8).Where(b => b.Type == "mvex").SelectMany(b => Inside(index, b.Start, b.At + b.Size)).Where(b => b.Type == "trex"))
                if (U32(index, defaults.Start + 4) == Id)
                    (Duration, Size, Flags) = (U32(index, defaults.Start + 12), U32(index, defaults.Start + 16), U32(index, defaults.Start + 20));
        }

        public Part At { get; }
        public uint Id { get; }
        public uint Scale { get; }
        public uint Duration { get; }
        public uint Size { get; }
        public uint Flags { get; }

        public List<uint> Sizes { get; } = [];
        public List<uint> Durations { get; } = [];
        public List<int> Shifts { get; } = [];
        /// <summary>The pictures one can begin with, counted from 1.</summary>
        public List<uint> Keys { get; } = [];
        public List<(long At, uint Count)> Runs { get; } = [];
        public long Length { get; set; }
    }

    private static void AddPiece(byte[] piece, long pieceAt, long fileLength, Dictionary<uint, Track> tracks)
    {
        foreach (var part in Inside(piece, 8).Where(b => b.Type == "traf"))
        {
            var header = Find(piece, part, "tfhd");
            var flags = U32(piece, header.Start) & 0xFFFFFF;
            if (!tracks.TryGetValue(U32(piece, header.Start + 4), out var track)) continue;
            var at = header.Start + 8;
            uint Next() => U32(piece, (at += 4) - 4);
            var from = pieceAt;
            if ((flags & 0x1) != 0) (from, at) = (BinaryPrimitives.ReadInt64BigEndian(piece.AsSpan(at)), at + 8);
            if ((flags & 0x2) != 0) at += 4;
            var (duration, size, kind) = (track.Duration, track.Size, track.Flags);
            if ((flags & 0x8) != 0) duration = Next();
            if ((flags & 0x10) != 0) size = Next();
            if ((flags & 0x20) != 0) kind = Next();

            var data = from;
            foreach (var part2 in Inside(piece, part.Start, part.At + part.Size))
            {
                if (part2.Type == "tfdt" && track.Durations.Count > 0)
                {
                    // It says when the piece begins: what was before lasts until then.
                    var begins = piece[part2.Start] == 1 ? BinaryPrimitives.ReadInt64BigEndian(piece.AsSpan(part2.Start + 4)) : U32(piece, part2.Start + 4);
                    if (begins > track.Length)
                    {
                        track.Durations[^1] += (uint)(begins - track.Length);
                        track.Length = begins;
                    }
                }
                if (part2.Type != "trun") continue;
                flags = U32(piece, part2.Start) & 0xFFFFFF;
                at = part2.Start + 4;
                var count = Next();
                if ((flags & 0x1) != 0) data = from + (int)Next();
                var first = (flags & 0x4) != 0 ? Next() : (uint?)null;
                var (run, taken) = (data, 0u);
                for (var i = 0; i < count; i++)
                {
                    var lasts = (flags & 0x100) != 0 ? Next() : duration;
                    var bytes = (flags & 0x200) != 0 ? Next() : size;
                    var its = (flags & 0x400) != 0 ? Next() : i == 0 && first is { } f ? f : kind;
                    var shift = (flags & 0x800) != 0 ? (int)Next() : 0;
                    if (data + bytes > fileLength) break; // its picture was not written any more
                    data += bytes;
                    taken++;
                    track.Sizes.Add(bytes);
                    track.Durations.Add(lasts);
                    track.Shifts.Add(shift);
                    if ((its & 0x10000) == 0) track.Keys.Add((uint)track.Sizes.Count);
                    track.Length += lasts;
                }
                if (taken > 0) track.Runs.Add((run, taken));
            }
        }
    }

    private static (string Type, long Size) Header(FileStream file, long at)
    {
        var header = new byte[16];
        file.Position = at;
        var read = file.ReadAtLeast(header, 16, throwOnEndOfStream: false);
        long size = U32(header, 0);
        if (size == 1 && read == 16) size = BinaryPrimitives.ReadInt64BigEndian(header.AsSpan(8));
        return (Encoding.Latin1.GetString(header, 4, 4), size);
    }

    private static byte[] Read(FileStream file, long at, long size)
    {
        if (size > 1 << 28) throw new InvalidDataException("The recording's index is damaged.");
        var bytes = new byte[size];
        file.Position = at;
        file.ReadExactly(bytes);
        return bytes;
    }

    private static List<Part> Inside(byte[] bytes, int from, int to = 0)
    {
        if (to == 0) to = bytes.Length;
        var parts = new List<Part>();
        while (from + 8 <= to)
        {
            var size = (int)U32(bytes, from);
            if (size < 8 || from + size > to) break;
            parts.Add(new Part(Encoding.Latin1.GetString(bytes, from + 4, 4), from, size, from + 8));
            from += size;
        }
        return parts;
    }

    private static Part Find(byte[] bytes, Part inside, string type)
    {
        foreach (var part in Inside(bytes, inside.Start, inside.At + inside.Size))
            if (part.Type == type) return part;
        throw new InvalidDataException($"The recording's index is damaged: no {type}.");
    }

    private static uint U32(byte[] bytes, int at) => BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(at));

    // ------------------------------------------------------------------ writing

    /// <summary>The one index of the whole file.</summary>
    private static byte[] Whole(byte[] index, List<Track> tracks, out TimeSpan length)
    {
        var movie = Inside(index, 8).First(b => b.Type == "mvhd");
        var scale = U32(index, movie.Start + (index[movie.Start] == 1 ? 20 : 12));
        long Lasts(Track track) => track.Length * scale / track.Scale;
        var longest = tracks.Max(Lasts);
        var to = new Writer();
        to.Box("moov", () =>
        {
            foreach (var part in Inside(index, 8))
            {
                if (part.Type == "mvex") continue;
                if (part.Type == "mvhd")
                {
                    to.CopyWithLength(index, part, before: index[part.Start] == 1 ? 24 : 16, longest);
                    continue;
                }
                if (part.Type != "trak")
                {
                    to.Copy(index, part);
                    continue;
                }
                if (tracks.Find(t => t.At == part) is not { } track) continue; // nothing of it was written
                to.Box("trak", () =>
                {
                    foreach (var inner in Inside(index, part.Start, part.At + part.Size))
                    {
                        if (inner.Type == "tkhd") to.CopyWithLength(index, inner, before: index[inner.Start] == 1 ? 28 : 20, Lasts(track));
                        else if (inner.Type == "mdia") to.Box("mdia", () => Media(to, index, inner, track));
                        else to.Copy(index, inner);
                    }
                });
            }
        });
        length = TimeSpan.FromSeconds((double)longest / scale);
        return to.ToArray();
    }

    private static void Media(Writer to, byte[] index, Part media, Track track)
    {
        foreach (var part in Inside(index, media.Start, media.At + media.Size))
        {
            if (part.Type == "mdhd") to.CopyWithLength(index, part, before: index[part.Start] == 1 ? 24 : 16, track.Length);
            else if (part.Type != "minf") to.Copy(index, part);
            else
                to.Box("minf", () =>
                {
                    foreach (var inner in Inside(index, part.Start, part.At + part.Size))
                    {
                        if (inner.Type != "stbl") to.Copy(index, inner);
                        else to.Box("stbl", () => Table(to, index, Find(index, inner, "stsd"), track));
                    }
                });
        }
    }

    private static void Table(Writer to, byte[] index, Part description, Track track)
    {
        to.Copy(index, description);
        to.Table("stts", Repeats(track.Durations), r => { to.U32(r.Count); to.U32(r.Value); });
        if (track.Shifts.Any(s => s != 0)) to.Table("ctts", Repeats(track.Shifts), r => { to.U32(r.Count); to.U32((uint)r.Value); }, version: 1);
        if (track.Keys.Count < track.Sizes.Count) to.Table("stss", track.Keys, to.U32);

        var runs = new List<(uint First, uint Count)>();
        for (var i = 0; i < track.Runs.Count; i++)
            if (i == 0 || track.Runs[i].Count != runs[^1].Count) runs.Add(((uint)i + 1, track.Runs[i].Count));
        to.Table("stsc", runs, r => { to.U32(r.First); to.U32(r.Count); to.U32(1); });
        to.Box("stsz", () =>
        {
            to.U32(0);
            to.U32(0);
            to.U32((uint)track.Sizes.Count);
            foreach (var size in track.Sizes) to.U32(size);
        });
        to.Table("co64", track.Runs, r => { to.U32((uint)(r.At >> 32)); to.U32((uint)r.At); });
    }

    private static List<(uint Count, T Value)> Repeats<T>(List<T> values) where T : IEquatable<T>
    {
        var all = new List<(uint Count, T Value)>();
        foreach (var value in values)
        {
            if (all.Count > 0 && all[^1].Value.Equals(value)) all[^1] = (all[^1].Count + 1, value);
            else all.Add((1, value));
        }
        return all;
    }

    private sealed class Writer
    {
        private readonly MemoryStream _to = new();

        public void U32(uint value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            _to.Write(bytes);
        }

        public void Box(string type, Action content)
        {
            var at = _to.Position;
            U32(0);
            _to.Write(Encoding.Latin1.GetBytes(type));
            content();
            var end = _to.Position;
            _to.Position = at;
            U32((uint)(end - at));
            _to.Position = end;
        }

        public void Table<T>(string type, List<T> rows, Action<T> row, uint version = 0) => Box(type, () =>
        {
            U32(version << 24);
            U32((uint)rows.Count);
            foreach (var one in rows) row(one);
        });

        public void Copy(byte[] from, Part part) => _to.Write(from, part.At, part.Size);

        /// <summary>Copies a header, and writes the length into it.</summary>
        /// <param name="before">Bytes of its content before the length.</param>
        public void CopyWithLength(byte[] from, Part part, int before, long length)
        {
            var at = (int)_to.Position;
            Copy(from, part);
            var target = _to.GetBuffer().AsSpan(at + 8 + before);
            if (from[part.Start] == 1) BinaryPrimitives.WriteInt64BigEndian(target, length);
            else BinaryPrimitives.WriteUInt32BigEndian(target, (uint)Math.Min(length, uint.MaxValue));
        }

        public byte[] ToArray() => _to.ToArray();
    }
}
