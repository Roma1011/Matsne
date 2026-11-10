using System.Diagnostics;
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
            Check.That(pictures.Count > pictures[^1].Time * 28 / 1000, $"only {pictures.Count} pictures in {pictures[^1].Time} ms");
        }
    });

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
        Check.Equal("1280×720", $"{server.Description!["width"]}×{server.Description["height"]}");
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
                Check.That(recorder.FramesWritten is > 80 and < 100, "pictures written: " + recorder.FramesWritten);
                var (pictures, length) = Mp4Index(System.IO.File.ReadAllBytes(file));
                Check.That(pictures == recorder.FramesWritten && length is > 2.7 and < 3.5,
                    $"{recorder.FramesWritten} pictures were written and {recorder.FramesDropped} left out, but the file has {pictures} in {length:0.00} s");
            }
            var player = new MediaPlayer();
            var opened = new TaskCompletionSource<string?>();
            player.MediaOpened += (_, _) => opened.TrySetResult(null);
            player.MediaFailed += (_, e) => opened.TrySetResult(e.ErrorException.Message);
            player.Open(new Uri(file));
            Check.Equal(null, await opened.Task.WaitAsync(TimeSpan.FromSeconds(10)), "Windows' player");
            Check.Equal(1280, player.NaturalVideoWidth);
            // Not its length: the player sometimes says 2 seconds for a file that is complete, so that is read from the file above.
            player.Close();
        }
        finally
        {
            await Task.Delay(200);
            System.IO.Directory.Delete(System.IO.Path.GetDirectoryName(file)!, recursive: true);
        }
    });

    /// <summary>What the index of an MP4 file says: the pictures of its first track, and its length in seconds.</summary>
    private static (uint Pictures, double Seconds) Mp4Index(byte[] file)
    {
        uint Number(int at) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
        var header = file.AsSpan().IndexOf("mvhd"u8) + 4;
        var sizes = file.AsSpan().IndexOf("stsz"u8) + 4;
        Check.That(header > 4 && sizes > 4, "the file has no index");
        var length = file[header] == 0
            ? Number(header + 16) / (double)Number(header + 12)
            : (Number(header + 24) * 4294967296.0 + Number(header + 28)) / Number(header + 20);
        return (Number(sizes + 8), length);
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
        var destination = stream.Destinations[0];
        await Until(() => destination.Waiting.TotalSeconds < 0.5, 20, "the stream is up to date again", stream);
        await Task.Delay(3000);
        var leftOut = destination.Dropped;
        await Task.Delay(6000);
        Check.Equal(leftOut, destination.Dropped, "pictures are still left out: " + Problem(stream));
        Check.That(leftOut < 200 && destination.Waiting.TotalSeconds < 1, "it did not settle: " + Problem(stream));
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
    private readonly DispatcherTimer _tick;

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
        _tick = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) =>
        {
            (turn.Angle, text.Text) = (++frames * 3 % 360, "Picture " + frames);
            if (!noise) return;
            Random.Shared.NextBytes(colours);
            clouds.WritePixels(new Int32Rect(0, 0, 20, 12), colours, 20 * 4, 0);
        }, Dispatcher.CurrentDispatcher);
    }

    public IntPtr Handle => new WindowInteropHelper(_window).Handle;

    public void Dispose()
    {
        _tick.Stop();
        _window.Close();
        SetThreadExecutionState(0x80000000);
    }

    private void ToTheBack() => SetWindowPos(Handle, 1, 0, 0, 0, 0, 0x13);

    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
