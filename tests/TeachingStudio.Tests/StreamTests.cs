using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TeachingStudio.Engine;

namespace TeachingStudio.Tests;

/// <summary>Going live: from a window to a live service on this computer, without the internet.</summary>
public static class StreamTests
{
    private const string Key = "live_secret_1234";
    private const int Rate = 48000;

    [Test]
    public static void LongMessagesAndLongStreamsArePackedInChunks()
    {
        var body = Enumerable.Range(0, 300).Select(i => (byte)i).ToArray();
        var packed = RtmpConnection.Pack(6, 9, 1, 0x01020304, body, 128);
        // 12 bytes of header, the long time before every chunk, one byte before the second and third
        Check.Equal(12 + 4 + 128 + 1 + 4 + 128 + 1 + 4 + 44, packed.Length);
        Check.Sequence(new byte[] { 6, 0xFF, 0xFF, 0xFF, 0, 1, 44, 9, 1, 0, 0, 0, 1, 2, 3, 4, 0, 1 }, packed.Take(18), "header");
        Check.Sequence(new byte[] { 0xC6, 1, 2, 3, 4, 128, 129 }, packed.Skip(144).Take(7), "second chunk");
        Check.Equal(12, RtmpConnection.Pack(3, 20, 0, 5, []).Length, "an empty message");
    }

    [Test]
    public static void CommandsAreReadAsTheyWereWritten()
    {
        var read = Amf.Read(Amf.Write("connect", 1, null, true, new Amf.Object([("app", "live"), ("n", 2.5)]), new Amf.List([("w", 1920)])));
        Check.Sequence(new object?[] { "connect", 1.0, null, true }, read.Take(4));
        Check.Equal("live", ((Dictionary<string, object?>)read[4]!)["app"]);
        Check.Equal(1920.0, ((Dictionary<string, object?>)read[5]!)["w"]);
        Check.Equal(1, Amf.Read([2, 0, 1, 65, 2, 0, 200, 65]).Count, "a broken end is left out");
    }

    [Test]
    public static void PicturesAreSplitIntoTheirUnits()
    {
        byte[] data = [0, 0, 0, 1, 9, 0xF0, 0, 0, 0, 1, 0x67, 1, 2, 3, 0, 0, 1, 0x68, 5, 0, 0, 1, 0x65, 0, 0, 3, 1, 7];
        Check.Sequence(["9,240", "103,1,2,3", "104,5", "101,0,0,3,1,7"], H264.Split(data).Select(p => string.Join(",", data[p])));
        var header = H264.Header([0x67, 0x64, 0, 0x28, 9], [0x68, 1]);
        Check.Equal("1700000000" + "01640028FFE10005" + "6764002809" + "010002" + "6801", Convert.ToHexString(header));
    }

    [Test]
    public static void PicturesKeepTheirColours()
    {
        // Width 38: the last pixels are done one by one, the others many at once. Both must give the same.
        const int width = 38, height = 4;
        foreach (var (b, g, r, y, u, v) in new[] { (0, 0, 0, 16, 128, 128), (255, 255, 255, 235, 128, 128), (0, 0, 255, 63, 102, 240), (0, 255, 0, 173, 42, 26), (255, 0, 0, 32, 240, 118) })
        {
            var rgb = new byte[width * height * 4];
            for (var i = 0; i < rgb.Length; i += 4) (rgb[i], rgb[i + 1], rgb[i + 2]) = ((byte)b, (byte)g, (byte)r);
            var made = new byte[Nv12.Size(width, height)];
            Nv12.FromRgb(rgb, width, height, made);
            Check.That(made.Take(width * height).All(m => Math.Abs(m - y) <= 1), $"light of {r},{g},{b}: {string.Join(" ", made.Take(width))}");
            Check.That(made.Skip(width * height).Index().All(m => Math.Abs(m.Item - (m.Index % 2 == 0 ? u : v)) <= 1), $"colour of {r},{g},{b}: {string.Join(" ", made.Skip(width * height))}");
        }

        // Every pixel at its place: the wide picture must equal the same picture done in narrow strips.
        var random = new byte[64 * 4 * 4];
        new Random(1).NextBytes(random);
        var whole = new byte[Nv12.Size(64, 4)];
        Nv12.FromRgb(random, 64, 4, whole);
        for (var x = 0; x < 64; x += 2)
        {
            var strip = new byte[2 * 4 * 4];
            for (var row = 0; row < 4; row++) Array.Copy(random, (row * 64 + x) * 4, strip, row * 8, 8);
            var alone = new byte[Nv12.Size(2, 4)];
            Nv12.FromRgb(strip, 2, 4, alone);
            for (var row = 0; row < 6; row++)
                Check.Sequence(alone.Skip(row * 2).Take(2), whole.Skip(row * 64 + x).Take(2), $"row {row}, column {x}");
        }
    }

    [Test]
    public static void SoundStaysAtItsPlaceInTime()
    {
        var track = new SoundTrack();
        var heard = new float[4800 * 2];
        // It arrives in pieces of 10 ms, sometimes a little late: the pieces still follow each other without a gap.
        for (var i = 1; i <= 40; i++) track.Add(Sound(480, 0.5f), i * 480 + (i % 3 - 1) * 200);
        track.AddTo(4800, heard);
        Check.That(heard.All(v => v == 0.5f), "there is a gap in even sound");

        // A pause, then sound again: it comes at its time, not where the last one ended.
        track.Add(Sound(480, 0.25f), Rate);
        heard = new float[960 * 2];
        track.AddTo(Rate - 960, heard);
        Check.That(heard.Take(480 * 2).All(v => v == 0) && heard.Skip(480 * 2).All(v => v == 0.25f), "sound after a pause is not at its place");

        // Too late to be mixed: left out, and what follows is right again.
        track.Add(Sound(480, 1f), Rate - 200);
        track.Add(Sound(4800, 0.1f), Rate * 2);
        heard = new float[4800 * 2];
        track.AddTo(Rate * 2 - 4800, heard);
        Check.That(heard.All(v => v == 0.1f), "late sound was mixed in");

        // Not wanted (switched off): nothing is added, and nothing is left for later.
        track.Add(Sound(4800, 1f), Rate * 2 + 4800);
        heard = new float[4800 * 2];
        track.AddTo(Rate * 2, heard, wanted: false);
        track.AddTo(Rate * 2, heard);
        Check.That(heard.All(v => v == 0), "sound that was switched off is heard");
    }

    [Test]
    public static void AClockThatRunsDifferentlyIsFollowed()
    {
        foreach (var fast in new[] { 0.999, 1.001 }) // far worse than any real sound card
        {
            var track = new SoundTrack();
            var piece = new float[960 * 2];
            double now = 0;
            long mixed = 0;
            var gaps = 0;
            for (var i = 0; i < 6000; i++) // a minute
            {
                now += 480 * fast;
                track.Add(Sound(480, 0.5f), (long)now);
                while (mixed + 960 < now - SoundMixer.DelayFrames)
                {
                    Array.Clear(piece);
                    track.AddTo(mixed, piece);
                    if (mixed > 960) gaps += piece.Count(v => v == 0);
                    mixed += 960;
                }
            }
            Check.Equal(0, gaps, $"silent samples with a clock of {fast}");
        }
    }

    [Test]
    public static unsafe void AVideoGetsEveryPictureOneAfterTheOther()
    {
        foreach (var (kept, expected) in new[] { (1, "5|"), (3, "3,4,5|") })
        {
            var slot = new FrameSlot(kept);
            long seen = 0;
            var read = new List<int>();
            void Write(int value)
            {
                var pixels = stackalloc byte[4];
                pixels[0] = (byte)value;
                slot.Write(pixels, 4, 1, 1);
            }
            bool Read() => slot.TryRead(ref seen, (pixels, _, _) => read.Add(pixels[0]));

            for (var i = 1; i <= 5; i++) Write(i);
            while (Read()) { }
            Check.Equal(expected, string.Join(",", read) + "|", $"with {kept} kept");
            Check.That(!Read(), "a picture is read twice");
            Write(6);
            Check.That(Read() && read[^1] == 6 && seen == slot.Sequence, "the next picture");
        }
    }

    [Test]
    public static void ABusyComputerGetsARestAndTriesAgain()
    {
        var pace = new Pace(60);
        var seconds = 0;
        void Pass(int count, int missed)
        {
            for (var i = 0; i < count; i++, seconds++)
            {
                pace.Miss(missed);
                pace.EndSecond();
            }
        }
        int UntilItChanges(int missed)
        {
            var (was, since) = (pace.IsHalved, seconds);
            while (pace.IsHalved == was && seconds - since < 2000) Pass(1, missed);
            return seconds - since;
        }

        Pass(3, 60); // the start says nothing
        Pass(100, 3);
        for (var i = 0; i < 20; i++) // a hiccup now and then is none either
        {
            Pass(1, 30);
            Pass(4, 0);
        }
        Check.Equal(60, pace.PicturesPerSecond, "it goes down for nothing");
        Check.Equal(3, UntilItChanges(10), "seconds until it goes down");
        Check.Equal(30, pace.PicturesPerSecond);
        Check.Sequence([true, false, true, false], new long[] { 0, 1, 2, 3 }.Select(pace.IsNew), "every second picture is new");
        Check.Equal(60, UntilItChanges(0), "seconds until it tries again");
        Check.Sequence([true, true], new long[] { 0, 1 }.Select(pace.IsNew));
        // Still too much: it does not go up and down all the time.
        UntilItChanges(10);
        Check.Equal(120, UntilItChanges(0), "the second rest");
        UntilItChanges(10);
        Check.Equal(240, UntilItChanges(0), "the third rest");
        // It went well for long: what comes later is something new.
        Pass(100, 0);
        UntilItChanges(10);
        Check.Equal(60, UntilItChanges(0), "the rest after a good time");

        var slow = new Pace(30);
        for (var i = 0; i < 50; i++)
        {
            slow.Miss(20);
            slow.EndSecond();
        }
        Check.Equal(30, slow.PicturesPerSecond, "30 is never halved");
    }

    [Test]
    public static void ABusyComputerStillSendsAnEvenPicture() => WithWindow(async window =>
    {
        await using var server = new LiveServer();
        using var stream = Stream(window, server);
        var busy = true;
        stream.BeforePicture = () => { if (busy) Thread.Sleep(90); };
        await stream.StartAsync();
        Check.Equal(60, stream.PicturesPerSecond);
        await Until(() => stream.PicturesPerSecond == 30, 12, "it goes down to 30", stream);
        busy = false;
        await Task.Delay(500);
        var (from, changed, at) = (stream.Elapsed, stream.PicturesChanged, server.Pieces.Last(p => p.IsPicture).Time);
        await Task.Delay(4500);
        var changes = (stream.PicturesChanged - changed) / (stream.Elapsed - from).TotalSeconds;
        await stream.StopAsync();
        Check.Equal(null, stream.Error);
        Check.That(changes is > 28 and < 31, $"{changes:0.0} new pictures a second");
        var pictures = server.Pieces.Where(p => p.IsPicture).ToList();
        var later = pictures.Where(p => p.Time > at).ToList();
        Check.That(later.Zip(later.Skip(1)).All(p => p.Second.Time - p.First.Time <= 34), "the pictures do not come evenly");
        var keys = pictures.Where(p => p.IsKey).Select(p => p.Time).ToList();
        Check.That(keys.Zip(keys.Skip(1)).All(k => k.Second - k.First < 2500), "key pictures at " + string.Join(", ", keys));
    });

    [Test]
    public static void AStreamArrivesAsTheServicesWantIt() => WithWindow(async window =>
    {
        await using var server = new LiveServer();
        await using var second = new LiveServer(secure: true);
        RtmpConnection.TestCertificates = (_, _, _, _) => true;
        using var stream = Stream(window, server, second);
        await stream.StartAsync();
        Check.That(stream.Destinations.All(d => d.State == StreamState.Live), "not live: " + Problem(stream));
        await Until(() => server.Pieces.LastOrDefault(p => p.IsPicture)?.Time >= 5000, 15, "five seconds of stream");
        await stream.StopAsync();
        Check.Equal(null, stream.Error);
        Check.Sequence([], server.Problems.Concat(second.Problems), "problems of the receiver");
        await Until(() => server.Commands.Contains("deleteStream"), 3, "the goodbye");
        Check.Sequence(["connect", "releaseStream", "FCPublish", "createStream", "publish", "FCUnpublish", "deleteStream"], server.Commands, "commands");
        Check.Equal(Key, server.Key);
        Check.Equal(1, server.Pongs, "answers to \"are you there?\"");
        Check.Equal(1280.0, server.Description!["width"]);

        foreach (var one in new[] { server, second })
        {
            var all = one.Pieces.ToList();
            Check.That(all[0] is { Type: 9, Time: 0 } && all[0].Body[1] == 0, "the picture is not described first");
            Check.That(all[1].Type == 8 && all[1].Body.AsSpan().SequenceEqual(StreamEncoder.AudioHeader), "the sound is not described second");
            var pictures = all.Where(p => p.IsPicture).ToList();
            Check.That(pictures[0].IsKey && pictures[0].Time == 0, "it does not begin with a key picture");
            var keys = pictures.Where(p => p.IsKey).Select(p => p.Time).ToList();
            Check.That(keys.Count >= 3 && keys.Zip(keys.Skip(1)).All(k => k.Second - k.First is > 1900 and < 2100), "key pictures at " + string.Join(", ", keys));
            Check.That(all.Zip(all.Skip(1)).All(p => p.First.Time <= p.Second.Time), "times go backwards");
            var sounds = all.Where(p => p.IsSound).ToList();
            Check.That(sounds.Zip(sounds.Skip(1)).All(p => p.Second.Time - p.First.Time is 21 or 22), "the sound has gaps");
            Check.That(Math.Abs(sounds[^1].Time - pictures[^1].Time) < 200, "picture and sound end apart");
            Check.That(pictures.Skip(10).Average(p => p.Body.Length) > 2000, "the picture does not move. It is not the window's, or the screen is off");
            Check.That(pictures.Count > pictures[^1].Time * 57 / 1000, $"only {pictures.Count} pictures in {pictures[^1].Time} ms");
        }
        Check.Equal(60.0, server.Description["framerate"]);
        Check.That(stream.PicturesChanged > stream.Elapsed.TotalSeconds * 50, $"only {stream.PicturesChanged} new pictures in {stream.Elapsed.TotalSeconds:0.0} s");
    });

    [Test]
    public static void AProgramIsHeardWithWhatItStartedAndOnlyOnce()
    {
        var running = new Dictionary<int, (int Parent, string File)>
        {
            [10] = (1, "chrome.exe"), [11] = (10, "chrome.exe"), [12] = (10, "chrome.exe"), [20] = (1, "steam.exe"), [21] = (20, "game.exe"), [30] = (31, "a.exe"), [31] = (30, "b.exe"),
        };
        Check.Sequence([10], SoundPrograms.Roots(["Chrome.exe"], running));
        Check.Sequence([21], SoundPrograms.Roots(["game.exe"], running), "a game without the program that started it");
        Check.Sequence([20], SoundPrograms.Roots(["game.exe", "steam.exe"], running), "the game is heard with Steam already");
        Check.Sequence([30], SoundPrograms.Roots(["a.exe"], running), "process numbers that were used again");
        Check.Sequence(Array.Empty<int>(), SoundPrograms.Roots(["other.exe"], running));
    }

    [Test]
    public static void ViewersHearOneProgramAndNotAnother() => Task.Run(async () =>
    {
        // Two programs play tones that are quiet and so high that hardly anybody hears them.
        const int wanted = 17000, other = 19000;
        using var one = TestProgram.WithTone(wanted);
        using var two = TestProgram.WithTone(other);
        var (first, second) = (System.IO.Path.GetFileName(one.File), System.IO.Path.GetFileName(two.File));
        await Until(() => SoundPrograms.List().Count(p => p.IsPlaying && (p.File == first || p.File == second)) == 2, 10, "both programs play");

        var clock = Stopwatch.StartNew();
        using var mixer = new SoundMixer("", useMicrophone: false, useComputer: true, [first], clock);
        await Task.Delay(1500);
        var heard = await LoudnessAsync();
        Check.Equal(null, mixer.ComputerError);
        Check.That(heard.Wanted > 0.005 && heard.Other < heard.Wanted / 50, $"the chosen program {heard.Wanted:0.00000}, the other one {heard.Other:0.00000}");
        mixer.Programs = [second];
        await Task.Delay(1500);
        heard = await LoudnessAsync();
        Check.That(heard.Other > 0.005 && heard.Wanted < heard.Other / 50, $"after the change: {heard.Wanted:0.00000} and {heard.Other:0.00000}");
        mixer.Programs = [];
        await Task.Delay(800);
        heard = await LoudnessAsync();
        Check.That(heard is { Wanted: < 0.0001, Other: < 0.0001 }, "nothing is chosen, but something is heard");

        async Task<(double Wanted, double Other)> LoudnessAsync()
        {
            const int length = 9600;
            var samples = new short[length * 2];
            var from = clock.ElapsedTicks * 48000 / Stopwatch.Frequency - SoundMixer.DelayFrames;
            await Task.Delay(300);
            mixer.Mix(from, samples);
            return (Of(wanted), Of(other));

            double Of(int hertz)
            {
                double re = 0, im = 0;
                for (var i = 0; i < length; i++)
                {
                    var (sin, cos) = Math.SinCos(2 * Math.PI * hertz * i / 48000);
                    re += samples[i * 2] / 32768.0 * cos;
                    im += samples[i * 2] / 32768.0 * sin;
                }
                return Math.Sqrt(re * re + im * im) * 2 / length;
            }
        }
    }).GetAwaiter().GetResult();

    [Test]
    public static void WithoutAnEncoderOnTheGraphicsCardItIsSmaller() => WithWindow(async window =>
    {
        await using var server = new LiveServer();
        LiveStreamer.UseGraphicsCard = false;
        try
        {
            using var stream = new LiveStreamer(window, new StreamOptions(1920, 1080, "", false, false), [new StreamTarget("Service", server.Address, Key)]);
            await stream.StartAsync();
            await Until(() => server.Pieces.LastOrDefault(p => p.IsPicture)?.Time >= 4200, 15, "four seconds of stream", stream);
            await stream.StopAsync();
            Check.Equal(null, stream.Error);
        }
        finally
        {
            LiveStreamer.UseGraphicsCard = true;
        }
        Check.Equal("1280×720 at 30", $"{server.Description!["width"]}×{server.Description["height"]} at {server.Description["framerate"]}");
        Check.That(server.Pieces.Count(p => p.IsPicture) is > 110 and < 150, "pictures: " + server.Pieces.Count(p => p.IsPicture));
        var keys = server.Pieces.Where(p => p.IsKey).Select(p => p.Time).ToList();
        Check.That(keys.Count >= 3 && keys.Zip(keys.Skip(1)).All(k => k.Second - k.First is > 1900 and < 2300), "key pictures at " + string.Join(", ", keys));
        Check.That(server.Pieces.Where(p => p.IsPicture).Average(p => p.Body.Length) is > 1000 and < 30_000, "the size of the pictures");
    });

    [Test]
    public static void ARecordingIsAPlayableFile() => WithWindow(async window =>
    {
        var file = System.IO.Path.Combine(System.IO.Directory.CreateTempSubdirectory("ts-record").FullName, "test.mp4");
        try
        {
            using (var recorder = new LectureRecorder(window, file, 1280, 720, microphone: null))
            {
                await recorder.StartAsync();
                await Until(() => recorder.Elapsed.TotalSeconds > 3, 10, "three seconds of recording");
                await recorder.StopAsync();
                Check.Equal(null, recorder.Error);
                Check.That(recorder.FramesWritten is > 165 and < 200, "pictures written: " + recorder.FramesWritten);
                var (pictures, length) = Mp4Tracks(file).Pictures;
                Check.That(pictures == recorder.FramesWritten && length is > 2.7 and < 3.5,
                    $"{recorder.FramesWritten} pictures were written and {recorder.FramesDropped} left out, but the file has {pictures} in {length:0.00} s");
            }
            await PlaysAsync(file, width: 1280);
        }
        finally
        {
            await Task.Delay(200);
            System.IO.Directory.Delete(System.IO.Path.GetDirectoryName(file)!, recursive: true);
        }
    });

    [Test]
    public static void ARecordingThatBreaksOffIsSavedUpToThere() => WithWindow(async window =>
    {
        var folder = System.IO.Directory.CreateTempSubdirectory("ts-record").FullName;
        try
        {
            using var recorder = new LectureRecorder(window, System.IO.Path.Combine(folder, "test.mp4"), 1280, 720, microphone: "a test's own") { OpenMicrophone = _ => new Beeper() };
            // The computer is too busy for a second and a half: that long the picture before stays.
            var busy = false;
            recorder.BeforePicture = () =>
            {
                if (busy || recorder.Elapsed.TotalSeconds < 2) return;
                busy = true;
                Thread.Sleep(1500);
            };
            await recorder.StartAsync();
            await Until(() => recorder.Elapsed.TotalSeconds > 6, 10, "six seconds of recording");
            // What is on the disk now is what a power cut would leave.
            var rest = Path.Combine(folder, "rest.mp4");
            await using (var from = new FileStream(recorder.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            await using (var to = File.Create(rest)) await from.CopyToAsync(to);
            await recorder.StopAsync();
            Check.Equal(null, recorder.Error);
            Check.Equal(null, recorder.AudioError);
            Check.Equal(null, recorder.FormNote);

            var (pictures, sound) = Mp4Tracks(recorder.Path);
            Check.Equal((uint)recorder.FramesWritten, pictures.Count);
            Check.That(Math.Abs(pictures.Seconds - recorder.Elapsed.TotalSeconds) < 0.2, $"{pictures.Seconds:0.00} s of pictures in {recorder.Elapsed.TotalSeconds:0.00} s");
            Check.That(Math.Abs(pictures.Seconds - sound!.Value.Seconds) < 0.3, $"the sound lasts {sound.Value.Seconds:0.00} s, the pictures {pictures.Seconds:0.00} s");

            Check.That(RecordingFile.Complete(rest) is { TotalSeconds: > 4.5 and < 6.5 }, "too little was saved");
            var saved = Mp4Tracks(rest);
            Check.That(saved.Pictures.Seconds > 4.5 && Math.Abs(saved.Pictures.Seconds - saved.Sound!.Value.Seconds) < 0.8, $"{saved}");
            Check.Equal(null, RecordingFile.Complete(rest)); // it is an ordinary file now
            await PlaysAsync(rest, width: 1280);

            // Cut anywhere, it is never worse than up to the cut.
            var bytes = File.ReadAllBytes(recorder.Path);
            foreach (var length in new[] { 10, 90, 700, 5000 })
            {
                File.WriteAllBytes(rest, bytes[..length]);
                Check.That(RecordingFile.Complete(rest) is null or { TotalSeconds: 0 }, $"{length} bytes became a recording");
            }
        }
        finally
        {
            await Task.Delay(200);
            Directory.Delete(folder, recursive: true);
        }
    });

    /// <summary>A microphone that is heard late, pauses for a second, and gives a tone otherwise.</summary>
    private sealed class Beeper : ISoundSource
    {
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private long _given = 14_400; // it begins 0.3 seconds late

        public string Name => "Beeper";

        public List<float>? Read(out long time)
        {
            Thread.Sleep(10);
            if (_given is > 96_000 and < 144_000) _given = 144_000; // from 2 to 3 seconds there is nothing
            time = _given * 10_000_000 / 48_000;
            var due = _clock.ElapsedMilliseconds * 48;
            if (due <= _given) return null;
            var sound = new List<float>();
            for (; _given < due; _given++) sound.AddRange([(float)Math.Sin(_given * 0.05) / 4, (float)Math.Sin(_given * 0.05) / 4]);
            return sound;
        }

        public void Dispose() { }
    }

    private static async Task PlaysAsync(string file, int width)
    {
        var player = new MediaPlayer();
        var opened = new TaskCompletionSource<string?>();
        player.MediaOpened += (_, _) => opened.TrySetResult(null);
        player.MediaFailed += (_, e) => opened.TrySetResult(e.ErrorException.Message);
        player.Open(new Uri(file));
        Check.Equal(null, await opened.Task.WaitAsync(TimeSpan.FromSeconds(10)), "Windows' player");
        Check.Equal(width, player.NaturalVideoWidth);
        // Not its length: the player sometimes says 2 seconds for a file that is complete, so that is read from the file itself.
        player.Close();
    }

    [Test]
    public static void WithoutAnEncoderOnTheGraphicsCardARecordingIsLighter() => WithWindow(async window =>
    {
        var folder = System.IO.Directory.CreateTempSubdirectory("ts-record").FullName;
        LiveStreamer.UseGraphicsCard = false;
        try
        {
            using var recorder = new LectureRecorder(window, System.IO.Path.Combine(folder, "test.mp4"), 1280, 720, microphone: null);
            await recorder.StartAsync();
            await Until(() => recorder.Elapsed.TotalSeconds > 2, 10, "two seconds of recording");
            await recorder.StopAsync();
            Check.Equal(null, recorder.Error);
            var (pictures, length) = Mp4Tracks(recorder.Path).Pictures;
            Check.That(pictures == recorder.FramesWritten && pictures is > 50 and < 80 && length is > 1.8 and < 2.6, $"{pictures} pictures in {length:0.00} s");
        }
        finally
        {
            LiveStreamer.UseGraphicsCard = true;
            await Task.Delay(200);
            System.IO.Directory.Delete(folder, recursive: true);
        }
    });

    /// <summary>What the index of an ordinary MP4 file says of its first two tracks: how many pieces, and how long they last.</summary>
    internal static ((uint Count, double Seconds) Pictures, (uint Count, double Seconds)? Sound) Mp4Tracks(string path)
    {
        var file = File.ReadAllBytes(path);
        uint Number(int at) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
        // Box by box: what the pictures hide must not be taken for the index.
        var (at, index) = (0, 0..0);
        while (at + 16 <= file.Length)
        {
            var size = Number(at) == 1 ? Number(at + 12) : Number(at);
            if (file.AsSpan(at + 4, 4).SequenceEqual("moov"u8)) index = at..(at + (int)size);
            Check.That(size >= 8 && !file.AsSpan(at + 4, 4).SequenceEqual("moof"u8), "it is not an ordinary MP4 file");
            at += (int)size;
        }
        Check.Equal(file.Length, at, "the end of the last box");
        Check.That(index.End.Value > 0 && file.AsSpan(index).IndexOf("mvex"u8) < 0, "the file has no index of its own");
        var tracks = new List<(uint, double)>();
        for (var from = index.Start.Value; ;)
        {
            var header = file.AsSpan(from..index.End.Value).IndexOf("mdhd"u8);
            if (header < 0) break;
            header += from + 4;
            var sizes = file.AsSpan(header..index.End.Value).IndexOf("stsz"u8) + header + 4;
            tracks.Add((Number(sizes + 8), file[header] == 0
                ? Number(header + 16) / (double)Number(header + 12)
                : (Number(header + 24) * 4294967296.0 + Number(header + 28)) / Number(header + 20)));
            from = sizes;
        }
        return (tracks[0], tracks.Count > 1 ? tracks[1] : null);
    }

    [Test]
    public static void ALostConnectionComesBackByItself() => WithWindow(async window =>
    {
        await using var server = new LiveServer();
        using var stream = Stream(window, server);
        await stream.StartAsync();
        await Until(() => server.Pieces.Count(p => p.IsPicture) > 30, 10, "a second of stream");
        server.BreakConnections();
        await Until(() => stream.Destinations[0].State == StreamState.Reconnecting, 5, "the loss is noticed");
        Check.That(stream.Destinations[0].Problem is not null, "nothing says what happened");
        await Until(() => server.Pieces.Count(p => p.Connection == 2 && p.IsPicture) > 30, 15, "the stream comes back");
        Check.Equal(StreamState.Live, stream.Destinations[0].State);
        Check.Equal(null, stream.Destinations[0].Problem);
        var again = server.Pieces.Where(p => p.Connection == 2).ToList();
        Check.That(again[0].Type == 9 && again[0].Body[1] == 0 && again.First(p => p.IsPicture) is { IsKey: true, Time: 0 }, "it does not begin anew");
        await stream.StopAsync();
        Check.Equal(StreamState.Ended, stream.Destinations[0].State);
    });

    [Test]
    public static void AWrongKeyIsSaidAndNeverShown() => WithWindow(async window =>
    {
        // One service says no, one only hangs up, the third is fine and goes on.
        await using var no = new LiveServer { Behaves = LiveServer.Manner.SaysNo };
        await using var silent = new LiveServer { Behaves = LiveServer.Manner.HangsUp };
        await using var fine = new LiveServer();
        using var stream = Stream(window, no, silent, fine);
        await stream.StartAsync();
        await Until(() => stream.Destinations[1].State == StreamState.Failed, 15, "hanging up again and again is understood");
        Check.Equal(StreamState.Failed, stream.Destinations[0].State);
        Check.Equal(1, no.Connections, "a refused key is tried again");
        foreach (var refused in stream.Destinations.Take(2)) Check.That(refused.Problem!.Contains("stream key"), "it is not said that the key is wrong: " + refused.Problem);
        Check.That(!$"{stream.Destinations[0].Problem} {stream.Destinations[0].Answer}".Contains(Key), "the key is in the message");
        Check.Equal("stream …", stream.Destinations[0].Answer);
        Check.Equal(StreamState.Live, stream.Destinations[2].State);
        await stream.StopAsync();

        // With no service left, the stream ends and says why.
        using var alone = Stream(window, no);
        await alone.StartAsync();
        await alone.Finished.WaitAsync(TimeSpan.FromSeconds(5));
        Check.That(alone.Error?.Contains("stream key") == true, "the end is not explained: " + alone.Error);
    });

    [Test]
    public static void SlowInternetGetsFewerBitsInsteadOfADelay() => WithWindow(noise: true, test: async window =>
    {
        await using var server = new LiveServer { Speed = 250_000 }; // 2 Mbit/s for a stream of 6
        using var stream = Stream(window, server);
        await stream.StartAsync();
        await Until(() => stream.VideoBitrate < 3_000_000, 25, "the bitrate goes down", stream);
        Check.Equal(30, stream.PicturesPerSecond, "fewer bits are for fewer pictures");
        var destination = stream.Destinations[0];
        await Until(() => destination.Waiting.TotalSeconds < 0.5, 20, "the stream is up to date again", stream);
        await Task.Delay(3000);
        var leftOut = destination.Dropped;
        await Task.Delay(6000);
        Check.Equal(leftOut, destination.Dropped, "pictures are still left out: " + Problem(stream));
        Check.That(leftOut < 300 && destination.Waiting.TotalSeconds < 1, "it did not settle: " + Problem(stream));
        Check.Equal(StreamState.Live, destination.State);
        Check.That(stream.VideoBitrate is > 1_000_000 and < 2_000_000, "bits per second for a connection of 2 Mbit/s: " + stream.VideoBitrate);
        Console.WriteLine($"        {stream.VideoBitrate / 1e6:0.0} Mbit/s after {stream.Elapsed.TotalSeconds:0} s, {leftOut} pictures left out");
        await stream.StopAsync();
        var pictures = server.Pieces.Where(p => p.IsPicture).ToList();
        Check.That(pictures.Zip(pictures.Skip(1)).All(p => p.Second.Time - p.First.Time < 100 || p.Second.IsKey), "pictures are missing where viewers would see it break");
    });

    // ------------------------------------------------------------------ help

    private static LiveStreamer Stream(IntPtr window, params LiveServer[] servers) =>
        new(window, new StreamOptions(1280, 720, "", UseMicrophone: false, UseComputerSound: false),
            [.. servers.Select((s, i) => new StreamTarget("Service " + (i + 1), s.Address, Key))]);

    private static string Problem(LiveStreamer stream) => stream.Error + string.Join(", ", stream.Destinations.Select(d => $"{d.State} {d.Problem} {d.Answer} {d.SentBytes / 1000} KB sent, {d.Waiting.TotalSeconds:0.0} s waiting")) + $" at {stream.VideoBitrate} bit/s";

    internal static async Task Until(Func<bool> condition, int seconds, string what, LiveStreamer? stream = null)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed.TotalSeconds > seconds) throw new CheckFailed("did not happen within " + seconds + " s: " + what + (stream is null ? "" : " (" + Problem(stream) + ")"));
            await Task.Delay(20);
        }
    }

    private static List<float> Sound(int frames, float value) => [.. Enumerable.Repeat(value, frames * 2)];

    private static void WithWindow(Func<IntPtr, Task> test, bool noise = false)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        using var window = new MovingWindow(noise);
        var frame = new DispatcherFrame();
        Exception? problem = null;
        _ = RunAsync();
        Dispatcher.PushFrame(frame);
        if (problem is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(problem);

        async Task RunAsync()
        {
            try { await test(window.Handle); }
            catch (Exception e) { problem = e; }
            finally { frame.Continue = false; }
        }
    }
}

/// <summary>
/// A window that never stands still, behind all others. (Windows draws nothing outside the screens, and nothing at all
/// while the screen is off.)
/// </summary>
internal sealed class MovingWindow : IDisposable
{
    private readonly Window _window;
    private readonly EventHandler _tick;

    /// <param name="noise">Clouds that change all the time: they cost all the bits there are.</param>
    public MovingWindow(bool noise = false)
    {
        var turn = new RotateTransform { CenterX = 0.5, CenterY = 0.5 };
        var brush = new LinearGradientBrush(Colors.DarkBlue, Colors.Orange, 0) { RelativeTransform = turn, SpreadMethod = GradientSpreadMethod.Repeat };
        var clouds = new WriteableBitmap(20, 12, 96, 96, PixelFormats.Bgr32, null);
        var colours = new byte[20 * 12 * 4];
        var text = new TextBlock { FontSize = 60, Foreground = Brushes.White, Margin = new Thickness(40) };
        _window = new Window
        {
            Title = "ShowBright stream test", Width = 960, Height = 580, Left = 0, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual,
            ShowActivated = false, ShowInTaskbar = false, Content = new Grid { Background = noise ? new ImageBrush(clouds) : brush, Children = { text } },
        };
        _window.SourceInitialized += (_, _) => ToTheBack();
        _window.Show();
        ToTheBack();
        SetThreadExecutionState(0x80000003);
        var frames = 0;
        var clock = Stopwatch.StartNew();
        CompositionTarget.Rendering += _tick = (_, _) =>
        {
            // More than 60 times a second also when the screen is drawn 240 times.
            if (clock.ElapsedMilliseconds < 11) return;
            clock.Restart();
            (turn.Angle, text.Text) = (++frames * 1.5 % 360, "Picture " + frames);
            if (!noise) return;
            Random.Shared.NextBytes(colours);
            clouds.WritePixels(new Int32Rect(0, 0, 20, 12), colours, 20 * 4, 0);
        };
    }

    public IntPtr Handle => new WindowInteropHelper(_window).Handle;

    public void Dispose()
    {
        CompositionTarget.Rendering -= _tick;
        _window.Close();
        SetThreadExecutionState(0x80000000);
    }

    private void ToTheBack() => SetWindowPos(Handle, 1, 0, 0, 0, 0, 0x13);

    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
