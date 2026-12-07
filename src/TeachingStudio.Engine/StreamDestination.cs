using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Authentication;

namespace TeachingStudio.Engine;

/// <summary>Where a stream goes.</summary>
/// <param name="Name">For people: "Twitch".</param>
/// <param name="Address">rtmps://host/app</param>
/// <param name="Key">The stream key. Never written to a log.</param>
/// <param name="Height">The largest picture this service takes, by its height; 0: as large as it is made.</param>
public sealed record StreamTarget(string Name, string Address, string Key, int Height = 0)
{
    public override string ToString() => Name;
}

public enum StreamState { Connecting, Live, Reconnecting, Failed, Ended }

/// <summary>
/// Sends the stream to one service. A lost connection is opened again, for as long as the stream runs; what could not be
/// sent meanwhile is left out, so viewers are back at the present at once.
/// </summary>
public sealed class StreamDestination
{
    private const long Second = 10_000_000;
    /// <summary>More than this is waiting: leave it out and go on with the next key picture.</summary>
    private const long MostWaiting = 3 * Second;
    private static readonly int[] Pauses = [1, 2, 4, 8, 15];

    private readonly StreamTarget _target;
    private readonly Func<IEnumerable<(string, object)>> _description;
    private readonly Func<byte[]?> _videoHeader;
    private readonly Queue<StreamPacket> _queue = [];
    private readonly SemaphoreSlim _arrived = new(0);
    private readonly TaskCompletionSource _answered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _accepting, _needsKey;
    private long _newest, _sentBytes;

    internal StreamDestination(StreamTarget target, Func<IEnumerable<(string, object)>> description, Func<byte[]?> videoHeader)
    {
        _target = target;
        _description = description;
        _videoHeader = videoHeader;
    }

    public string Name => _target.Name;
    public StreamState State { get; private set; } = StreamState.Connecting;
    /// <summary>Why it is not live, in words; null while it is.</summary>
    public string? Problem { get; private set; }
    /// <summary>What the service itself said when it refused the stream; null otherwise. Never contains the key.</summary>
    public string? Answer { get; private set; }
    /// <summary>Pictures that were left out because the internet was too slow.</summary>
    public long Dropped { get; private set; }
    /// <summary>Everything sent so far.</summary>
    public long SentBytes => Interlocked.Read(ref _sentBytes);

    /// <summary>The service has taken or refused the stream, or could not be reached the first time.</summary>
    internal Task Answered => _answered.Task;

    /// <summary>How much of the stream still waits to be sent.</summary>
    public TimeSpan Waiting
    {
        get { lock (_queue) return _queue.Count == 0 ? TimeSpan.Zero : TimeSpan.FromTicks(_newest - _queue.Peek().Time); }
    }

    internal void Offer(StreamPacket packet)
    {
        lock (_queue)
        {
            if (!_accepting) return;
            if (_queue.Count > 0 && packet.Time - _queue.Peek().Time > MostWaiting)
            {
                Dropped += _queue.Count(p => p.IsVideo);
                _queue.Clear();
                _needsKey = true;
            }
            if (_needsKey)
            {
                if (packet is not { IsVideo: true, IsKey: true })
                {
                    if (packet.IsVideo && _newest > 0) Dropped++;
                    return;
                }
                _needsKey = false;
            }
            _queue.Enqueue(packet);
            _newest = packet.Time;
        }
        _arrived.Release();
    }

    internal async Task RunAsync(CancellationToken stop)
    {
        var (failures, doubts) = (0, 0);
        var worked = false; // the service has taken the stream before, so the key is right
        while (!stop.IsCancellationRequested)
        {
            var lived = Stopwatch.StartNew();
            var (wasLive, hungUp) = (false, false);
            string? said = null;
            try
            {
                using var patience = CancellationTokenSource.CreateLinkedTokenSource(stop);
                patience.CancelAfter(15_000);
                await using var connection = await RtmpConnection.OpenAsync(new Uri(_target.Address), _target.Key, patience.Token);
                lived.Restart();
                (State, Problem, wasLive) = (StreamState.Live, null, true);
                _answered.TrySetResult();
                await SendAsync(connection, stop);
                if (stop.IsCancellationRequested)
                {
                    await connection.EndAsync();
                    break;
                }
                Problem = $"The connection to {Name} was lost.";
            }
            catch (StreamRefusedException e) when (!worked)
            {
                Fail($"{Name} did not accept the stream key.", e.Message);
                return;
            }
            catch (Exception) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                hungUp = e is StreamEndedException;
                if (hungUp) said = e.Message;
                Problem = Explain(e);
            }
            finally
            {
                lock (_queue)
                {
                    _accepting = false;
                    _queue.Clear();
                }
            }

            // Twitch and YouTube answer a wrong key by closing the connection without a word: at once (which hardly
            // happens otherwise, so twice is enough), or some seconds after they took the stream.
            worked |= wasLive && lived.Elapsed.TotalSeconds >= 20;
            doubts = hungUp ? doubts + 3 : wasLive ? doubts + 2 : 0;
            if (!worked && doubts >= 6)
            {
                Fail(hungUp ? $"{Name} did not accept the stream key." : $"{Name} ends the connection after a moment. Usually that means the stream key is wrong.", said ?? "It took the stream and closed the connection within seconds.");
                return;
            }
            failures = wasLive && worked ? 0 : failures + 1;
            State = StreamState.Reconnecting;
            _answered.TrySetResult();
            try { await Task.Delay(TimeSpan.FromSeconds(Pauses[Math.Min(failures, Pauses.Length - 1)]), stop); }
            catch (OperationCanceledException) { break; }
        }
        State = StreamState.Ended;
        _answered.TrySetResult();
    }

    private void Fail(string why, string answer)
    {
        (Problem, Answer) = (why, answer);
        State = StreamState.Failed;
        _answered.TrySetResult();
    }

    private async Task SendAsync(RtmpConnection connection, CancellationToken stop)
    {
        await connection.SendDescriptionAsync(_description(), stop);
        lock (_queue) (_accepting, _needsKey) = (true, true);
        long start = -1;
        byte[]? described = null;
        while (!stop.IsCancellationRequested)
        {
            if (connection.Closed.IsCompleted) return;
            try
            {
                if (!await _arrived.WaitAsync(500, stop)) continue;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            StreamPacket? packet;
            lock (_queue) _queue.TryDequeue(out packet);
            if (packet is null) continue;

            // An internet connection that takes nothing for so long is gone. At the end, what is being sent may still arrive.
            using var patience = new CancellationTokenSource(15_000);
            await using var hurry = stop.Register(() => patience.CancelAfter(1000));
            var first = start < 0;
            if (first) start = packet.Time;
            if (packet.Time < start) continue; // sound from before the first picture
            var time = (uint)((packet.Time - start) / 10_000);
            if (packet is { IsVideo: true, IsKey: true } && _videoHeader() is { } header && !ReferenceEquals(header, described))
                await connection.SendAsync(new StreamPacket(true, true, 0, described = header), time, patience.Token);
            if (first) await connection.SendAsync(new StreamPacket(false, true, 0, StreamEncoder.AudioHeader), time, patience.Token);
            await connection.SendAsync(packet, time, patience.Token);
            Interlocked.Add(ref _sentBytes, packet.Body.Length);
        }
    }

    private string Explain(Exception e) => e switch
    {
        OperationCanceledException => $"{Name} does not answer. Check the internet connection.",
        StreamEndedException => $"{Name} closed the connection.",
        SocketException or IOException { InnerException: SocketException } => $"{Name} can't be reached. Check the internet connection.",
        AuthenticationException => $"The connection to {Name} is not secure, so nothing was sent. An antivirus or a proxy may be reading it.",
        _ => $"The connection to {Name} was lost.",
    };
}
