using System.Diagnostics;
using TeachingStudio.Engine.Interop;

namespace TeachingStudio.Engine;

/// <summary>
/// The sound of a live stream: the microphone, what the computer plays, or both, in one line of time. A source that
/// falls silent, is unplugged or comes back never holds up the picture or the other source.
/// </summary>
internal sealed class SoundMixer : IDisposable
{
    private const int Rate = Microphone.Rate, Channels = Microphone.Channels;
    /// <summary>Sound is mixed this much later than it is heard, so that every source has delivered it.</summary>
    public const int DelayFrames = Rate * 3 / 20;

    private readonly Stopwatch _clock;
    private readonly string _wanted;
    private readonly Thread[] _threads;
    private readonly SoundTrack _voice = new(), _computer = new();
    private volatile bool _stop, _useMicrophone, _useComputer;
    private volatile float _level;
    private volatile IReadOnlyList<string>? _programs;
    /// <summary>One for each program that is heard on its own.</summary>
    private volatile SoundTrack[] _programTracks = [];

    /// <param name="microphone">Empty: Windows' default one. Otherwise its id, or a part of its name.</param>
    /// <param name="useMicrophone">The microphone is heard from the start.</param>
    /// <param name="useComputer">What the computer plays is heard from the start.</param>
    /// <param name="programs">Of the computer only these programs are heard, by their file names; null: everything it plays.</param>
    /// <param name="clock">The stream's clock.</param>
    public SoundMixer(string microphone, bool useMicrophone, bool useComputer, IReadOnlyList<string>? programs, Stopwatch clock)
    {
        _programs = programs;
        _clock = clock;
        _wanted = microphone;
        (_useMicrophone, _useComputer) = (useMicrophone, useComputer);
        _threads = [Start("Stream microphone", ListenToMicrophone), Start("Stream computer sound", ListenToComputer)];
    }

    /// <summary>The microphone is heard. While it is not, it is closed, so Windows does not show it in use.</summary>
    public bool UseMicrophone { get => _useMicrophone; set => _useMicrophone = value; }
    /// <summary>What the computer plays is heard.</summary>
    public bool UseComputer { get => _useComputer; set => _useComputer = value; }
    /// <summary>Only these programs are heard, by their file names; null: everything the computer plays.</summary>
    public IReadOnlyList<string>? Programs { get => _programs; set => _programs = value; }

    /// <summary>The microphone that is heard; null while there is none.</summary>
    public string? MicrophoneName { get; private set; }
    /// <summary>Why the microphone is not heard; null while all is well.</summary>
    public string? MicrophoneError { get; private set; }
    /// <summary>Why the computer is not heard; null while all is well.</summary>
    public string? ComputerError { get; private set; }
    /// <summary>How loud it was just now, 0 to 1.</summary>
    public float Level => _level;

    /// <summary>The next piece of the mix as 16-bit samples, beginning at frame <paramref name="from"/> of the stream.</summary>
    public void Mix(long from, Span<short> target)
    {
        Span<float> mix = stackalloc float[target.Length];
        mix.Clear();
        _voice.AddTo(from, mix, _useMicrophone);
        _computer.AddTo(from, mix, _useComputer && _programs is null);
        foreach (var program in _programTracks) program.AddTo(from, mix, _useComputer && _programs is not null);
        var peak = 0f;
        for (var i = 0; i < mix.Length; i++)
        {
            var v = Math.Clamp(mix[i], -1f, 1f);
            peak = Math.Max(peak, Math.Abs(v));
            target[i] = (short)(v * 32767);
        }
        _level = Math.Max(peak, _level * 0.8f);
    }

    public void Dispose()
    {
        _stop = true;
        foreach (var thread in _threads) thread.Join(3000);
    }

    private long Now => _clock.ElapsedTicks * Rate / Stopwatch.Frequency;

    private static Thread Start(string name, Action listen)
    {
        var thread = new Thread(() =>
        {
            WinRT.InitializeThread();
            MF.MFStartup(MF.Version, 0);
            try { listen(); }
            finally { MF.MFShutdown(); }
        }) { IsBackground = true, Name = name };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        return thread;
    }

    private void ListenToMicrophone()
    {
        while (!_stop)
        {
            if (!_useMicrophone)
            {
                MicrophoneError = null;
                Wait(50);
                continue;
            }
            try
            {
                using var microphone = new Microphone(_wanted);
                (MicrophoneName, MicrophoneError) = (microphone.Name, null);
                while (!_stop && _useMicrophone)
                    if (microphone.Read(out _) is { Count: > 0 } sound) _voice.Add(sound, Now);
                MicrophoneName = null;
            }
            catch (Exception e)
            {
                (MicrophoneName, MicrophoneError) = (null, Microphone.Explain(e));
                Wait(3000); // it may be plugged in again
            }
        }
    }

    private void ListenToComputer()
    {
        while (!_stop)
        {
            if (!_useComputer)
            {
                ComputerError = null;
                Wait(50);
                continue;
            }
            if (_programs is not null)
            {
                ListenToPrograms();
                continue;
            }
            try
            {
                using var speakers = new ComputerSound();
                ComputerError = null;
                for (var i = 1; !_stop && _useComputer && _programs is null; i++)
                {
                    if (speakers.Read() is { Count: > 0 } sound) _computer.Add(sound, Now);
                    Thread.Sleep(10);
                    if (i % 200 == 0 && speakers.IsOutdated) break;
                }
            }
            catch (Exception e)
            {
                ComputerError = e.Message;
                Wait(2000);
            }
        }
    }

    /// <summary>Each chosen program on its own, also one that is opened, closed or chosen meanwhile.</summary>
    private void ListenToPrograms()
    {
        var heard = new Dictionary<int, (ProgramSound Sound, SoundTrack Track)>();
        var failed = new Dictionary<int, long>();
        ComputerError = null;
        try
        {
            for (var i = 0; !_stop && _useComputer && _programs is { } programs; i++)
            {
                if (i % 50 == 0) Look(programs);
                foreach (var (process, (program, track)) in heard.ToList())
                {
                    try
                    {
                        if (program.Read() is { Count: > 0 } sound) track.Add(sound, Now);
                    }
                    catch (CaptureException)
                    {
                        Forget(process); // looked for again in half a second
                    }
                }
                Thread.Sleep(10);
            }
        }
        finally
        {
            foreach (var process in heard.Keys.ToList()) Forget(process);
        }

        void Look(IReadOnlyList<string> programs)
        {
            var roots = SoundPrograms.Roots(programs);
            foreach (var gone in heard.Keys.Except(roots).ToList()) Forget(gone);
            string? problem = null;
            foreach (var root in roots.Where(r => !heard.ContainsKey(r) && Environment.TickCount64 - failed.GetValueOrDefault(r, -60_000) > 5000).Take(MostPrograms - heard.Count))
            {
                try
                {
                    heard[root] = (new ProgramSound(root), new SoundTrack());
                    failed.Remove(root);
                }
                catch (Exception e)
                {
                    failed[root] = Environment.TickCount64;
                    problem = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) ? e.Message : "Windows can hear single programs from version 2004 on. Choose everything the computer plays, or update Windows.";
                }
            }
            if (problem is not null || failed.Count == 0) ComputerError = problem;
            _programTracks = [.. heard.Values.Select(h => h.Track)];
        }

        void Forget(int process)
        {
            if (!heard.Remove(process, out var program)) return;
            program.Sound.Dispose();
            _programTracks = [.. heard.Values.Select(h => h.Track)];
        }
    }

    /// <summary>More processes than this are never listened to at once: some programs run dozens.</summary>
    private const int MostPrograms = 16;

    private void Wait(int milliseconds)
    {
        for (var i = 0; i < milliseconds && !_stop; i += 50) Thread.Sleep(50);
    }
}

/// <summary>The last seconds of one source, each frame at its place in the stream's time.</summary>
internal sealed class SoundTrack
{
    private const int Channels = Microphone.Channels, Frames = Microphone.Rate * 4;
    /// <summary>Further apart than this, the source paused or jumped; nearer, its clock only runs a little differently.</summary>
    private const int Jump = Microphone.Rate / 10, Drift = Microphone.Rate / 50;

    private readonly float[] _ring = new float[Frames * Channels];
    private readonly object _lock = new();
    private long _next = -1; // the frame after the last one that came
    private long _taken;     // everything before was mixed

    /// <param name="sound">Interleaved stereo that has just arrived.</param>
    /// <param name="now">The frame of the stream that is being heard at this moment.</param>
    public void Add(List<float> sound, long now)
    {
        lock (_lock)
        {
            var frames = sound.Count / Channels;
            var start = now - frames;
            var apart = start - _next;
            var skip = 0;
            if (_next < 0 || Math.Abs(apart) > Jump) _next = Math.Max(start, _taken);
            else if (apart > Drift) Put(sound, 0);   // the source is slow: one frame twice, which nobody hears
            else if (apart < -Drift) skip = 1;       // the source is fast: one frame less
            for (var i = skip; i < frames; i++) Put(sound, i);
        }
    }

    private void Put(List<float> sound, int frame)
    {
        if (_next >= _taken && _next < _taken + Frames)
        {
            var at = (int)(_next % Frames) * Channels;
            _ring[at] = sound[frame * Channels];
            _ring[at + 1] = sound[frame * Channels + 1];
        }
        _next++;
    }

    /// <summary>Adds the frames from <paramref name="from"/> on to the mix when they are wanted, and forgets them.</summary>
    public void AddTo(long from, Span<float> mix, bool wanted = true)
    {
        lock (_lock)
        {
            for (var i = 0; i < mix.Length / Channels; i++)
            {
                var at = (int)((from + i) % Frames) * Channels;
                if (wanted)
                {
                    mix[i * Channels] += _ring[at];
                    mix[i * Channels + 1] += _ring[at + 1];
                }
                _ring[at] = _ring[at + 1] = 0;
            }
            _taken = from + mix.Length / Channels;
        }
    }
}
