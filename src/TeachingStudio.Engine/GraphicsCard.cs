using System.Diagnostics;
using System.Runtime.InteropServices;
using TeachingStudio.Engine.Interop;

namespace TeachingStudio.Engine;

/// <summary>
/// One device of the graphics card that a video is made on from the window to the encoder: the captured picture, its size
/// and its colours never leave the card, so a large picture costs the processor next to nothing.
/// </summary>
internal sealed unsafe class GraphicsCard : IDisposable
{
    private static readonly Guid IID_ID3D11VideoDevice = new("10EC4D5B-975A-4689-B9E4-D0AAC30FE333");
    private static readonly Guid IID_ID3D11VideoContext = new("61F21C45-3C0E-4A74-9CEA-67100D9AD5E4");

    private IntPtr _device, _context, _videoDevice, _videoContext, _manager, _black;

    /// <summary>Throws when there is no card that can do it: then the processor makes the video.</summary>
    public GraphicsCard()
    {
        try
        {
            (_device, _context) = D3D11.CreateVideoDevice();
            _videoDevice = Com.Query(_device, IID_ID3D11VideoDevice, "Opening the graphics card for video");
            _videoContext = Com.Query(_context, IID_ID3D11VideoContext, "Opening the graphics card for video");
            Com.Check(MF.MFCreateDXGIDeviceManager(out var token, out _manager), "Opening the graphics card for video");
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int>)Com.Vtbl(_manager)[7])(_manager, _device, token), "Opening the graphics card for video");
            _black = D3D11.CreateBlackTexture(_device);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public IntPtr Device => _device;
    public IntPtr Context => _context;
    public IntPtr VideoDevice => _videoDevice;
    public IntPtr VideoContext => _videoContext;
    /// <summary>Tells the encoder which device its pictures are on (IMFDXGIDeviceManager).</summary>
    public IntPtr Manager => _manager;
    /// <summary>What is shown until there is a picture.</summary>
    public IntPtr Black => _black;

    public void Dispose()
    {
        Com.Release(ref _black);
        Com.Release(ref _manager);
        Com.Release(ref _videoContext);
        Com.Release(ref _videoDevice);
        Com.Release(ref _context);
        Com.Release(ref _device);
    }
}

/// <summary>
/// The newest pictures of a window, on the graphics card: what <see cref="FrameSlot"/> is for the processor. One reader
/// takes them one after the other and keeps the last one for as long as it needs it.
/// </summary>
/// <param name="kept">As many wait for the reader; one more is in its hand, and one is being filled.</param>
internal sealed unsafe class CardPictures(GraphicsCard card, int kept = 3) : IDisposable
{
    private sealed class Place
    {
        public IntPtr Texture;
        public uint Width, Height;
        public long Sequence;
        /// <summary>When Windows drew it, in <see cref="Now"/>'s time.</summary>
        public long Time;
    }

    private readonly object _lock = new();
    private readonly Place[] _places = [.. Enumerable.Range(0, kept + 2).Select(_ => new Place())];
    private Place? _held;
    private long _sequence;

    /// <summary>Pictures so far.</summary>
    public long Sequence => Interlocked.Read(ref _sequence);

    /// <summary>What the reader has in its hand: black until the first picture.</summary>
    public IntPtr Current => _held?.Texture ?? card.Black;

    public (uint Width, uint Height) CurrentSize => _held is { } held ? (held.Width, held.Height) : default;

    /// <summary>The time in which Windows says when a picture was drawn: the time since the computer started, in 100 ns.</summary>
    public static long Now => (long)(Stopwatch.GetTimestamp() * (10_000_000.0 / Stopwatch.Frequency));

    /// <summary>Copies a part of a texture in.</summary>
    public void Write(IntPtr texture, Box part, long time = 0)
    {
        Place place;
        lock (_lock)
        {
            place = _places.Where(p => p != _held).MinBy(p => p.Sequence)!;
            place.Sequence = 0; // not to be read while it is filled
        }
        var (width, height) = (part.Right - part.Left, part.Bottom - part.Top);
        if (place.Texture == 0 || place.Width != width || place.Height != height)
        {
            Com.Release(ref place.Texture);
            place.Texture = D3D11.CreateVideoTexture(card.Device, width, height);
            (place.Width, place.Height) = (width, height);
        }
        D3D11.CopyRegion(card.Context, place.Texture, texture, part);
        lock (_lock) (place.Sequence, place.Time) = (++_sequence, time);
    }

    /// <summary>Takes the first picture that is newer than <paramref name="seen"/>, if there is one, and lets go of the one before.</summary>
    public bool TryTake(ref long seen)
    {
        lock (_lock)
        {
            Place? next = null;
            foreach (var place in _places)
                if (place.Sequence > seen && place != _held && (next is null || place.Sequence < next.Sequence)) next = place;
            if (next is null) return false;
            // Too many wait: the oldest ones are what the reader missed.
            seen = next.Sequence;
            _held = next;
            return true;
        }
    }

    /// <summary>When the pictures that are newer than <paramref name="seen"/> were drawn.</summary>
    public IReadOnlyList<long> TimesAfter(long seen)
    {
        lock (_lock) return [.. _places.Where(p => p.Sequence > seen && p != _held).Select(p => p.Time)];
    }

    /// <summary>Takes the picture that was the newest one at a time, if it is newer than <paramref name="seen"/>, and lets go of the one before.</summary>
    public bool TryTakeAt(long time, ref long seen)
    {
        lock (_lock)
        {
            Place? newest = null;
            foreach (var place in _places)
                if (place.Sequence > seen && place != _held && place.Time <= time && (newest is null || place.Sequence > newest.Sequence)) newest = place;
            if (newest is null) return false;
            seen = newest.Sequence;
            _held = newest;
            return true;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _held = null;
            foreach (var place in _places) Com.Release(ref place.Texture);
        }
    }
}

/// <summary>
/// Turns pictures of any size into the encoder's (NV12, BT.709), on the graphics card: 1:1 when the sizes match, otherwise
/// scaled to fit, with black bars.
/// </summary>
internal sealed unsafe class CardConverter : IDisposable
{
    private static readonly Guid IID_IMFVideoSampleAllocatorEx = new("545b3a48-3283-4f62-866f-a62d8f598f9f");
    private static readonly Guid IID_IMFDXGIBuffer = new("e7174cfa-1c9e-48b1-8866-626226bfc258");
    private static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    private static readonly Guid AllocatorBindFlags = new("eacf97ad-065c-4408-bee3-fdcbfd128be2");
    private const int NoneFree = unchecked((int)0xC00D4A3E); // MF_E_SAMPLEALLOCATOR_EMPTY
    private const uint RenderTarget = 0x20, VideoEncoder = 0x400;

    private readonly GraphicsCard _card;
    private readonly uint _width, _height, _framesPerSecond;
    private IntPtr _allocator, _enumerator, _processor;
    private uint _fromWidth, _fromHeight;

    public CardConverter(GraphicsCard card, int width, int height, int framesPerSecond)
    {
        (_card, _width, _height, _framesPerSecond) = (card, (uint)width, (uint)height, (uint)framesPerSecond);
        var type = MF.CreateMediaType();
        var options = MF.CreateAttributes(1);
        try
        {
            var iid = IID_IMFVideoSampleAllocatorEx;
            Com.Check(MF.MFCreateVideoSampleAllocatorEx(ref iid, out _allocator), "Preparing pictures for the encoder");
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Com.Vtbl(_allocator)[3])(_allocator, card.Manager), "Preparing pictures for the encoder");
            MF.SetNv12(type, _width, _height, _framesPerSecond);
            MF.SetUInt32(options, AllocatorBindFlags, RenderTarget | VideoEncoder);
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr, IntPtr, int>)Com.Vtbl(_allocator)[7])(_allocator, 4, 24, options, type), "Preparing pictures for the encoder");
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            Marshal.Release(type);
            Marshal.Release(options);
        }
    }

    /// <summary>
    /// The picture as a sample for the encoder, to be released by the caller; 0 when the encoder still works on all there are.
    /// </summary>
    public IntPtr Convert(IntPtr picture, long time, long duration)
    {
        IntPtr sample = 0, buffer = 0, shared = 0, texture = 0;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Com.Vtbl(_allocator)[6])(_allocator, &sample);
        if (hr == NoneFree) return 0;
        Com.Check(hr, "Preparing a picture for the encoder");
        try
        {
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Com.Vtbl(sample)[40])(sample, 0, &buffer), "Preparing a picture for the encoder");
            shared = Com.Query(buffer, IID_IMFDXGIBuffer, "Preparing a picture for the encoder");
            var iid = IID_ID3D11Texture2D;
            uint index;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Com.Vtbl(shared)[3])(shared, &iid, &texture), "Preparing a picture for the encoder");
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Com.Vtbl(shared)[4])(shared, &index), "Preparing a picture for the encoder");
            Draw(picture, texture, index);
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Com.Vtbl(buffer)[6])(buffer, _width * _height * 3 / 2), "Preparing a picture for the encoder");
            MF.SetTime(sample, time, duration);
            return sample;
        }
        catch
        {
            Com.Release(ref sample);
            throw;
        }
        finally
        {
            Com.Release(ref texture);
            Com.Release(ref shared);
            Com.Release(ref buffer);
        }
    }

    private void Draw(IntPtr from, IntPtr to, uint index)
    {
        var size = D3D11.GetDesc(from);
        if (_processor == 0 || size.Width != _fromWidth || size.Height != _fromHeight) OpenProcessor(size.Width, size.Height);
        const string step = "Converting a picture for the encoder";
        IntPtr input = 0, output = 0;
        try
        {
            var inputView = stackalloc uint[4] { 0, 1, 0, 0 };         // any format, a 2D texture
            var outputView = stackalloc uint[4] { 2, 0, index, 1 };    // one of an array of 2D textures
            if (index == 0 && D3D11.GetDesc(to).ArraySize == 1) (outputView[0], outputView[3]) = (1, 0);
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint*, IntPtr*, int>)Com.Vtbl(_card.VideoDevice)[8])(_card.VideoDevice, from, _enumerator, inputView, &input), step);
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint*, IntPtr*, int>)Com.Vtbl(_card.VideoDevice)[9])(_card.VideoDevice, to, _enumerator, outputView, &output), step);
            var stream = new Stream { Enable = 1, InputSurface = input };
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, uint, Stream*, int>)Com.Vtbl(_card.VideoContext)[53])(_card.VideoContext, _processor, output, 0, 1, &stream), step);
        }
        finally
        {
            Com.Release(ref input);
            Com.Release(ref output);
        }
    }

    private void OpenProcessor(uint width, uint height)
    {
        const string step = "Preparing the graphics card to scale pictures";
        Com.Release(ref _processor);
        Com.Release(ref _enumerator);
        var content = new Content
        {
            InputRateNumber = _framesPerSecond, InputRateDivisor = 1, InputWidth = width, InputHeight = height,
            OutputRateNumber = _framesPerSecond, OutputRateDivisor = 1, OutputWidth = _width, OutputHeight = _height, Usage = 2, // the best quality
        };
        fixed (IntPtr* enumerator = &_enumerator, processor = &_processor)
        {
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Content*, IntPtr*, int>)Com.Vtbl(_card.VideoDevice)[10])(_card.VideoDevice, &content, enumerator), step);
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, IntPtr*, int>)Com.Vtbl(_card.VideoDevice)[4])(_card.VideoDevice, _enumerator, 0, processor), step);
        }
        (_fromWidth, _fromHeight) = (width, height);

        var context = _card.VideoContext;
        var vtbl = Com.Vtbl(context);
        var scale = Math.Min((double)_width / width, (double)_height / height);
        var (w, h) = ((int)Math.Round(width * scale), (int)Math.Round(height * scale));
        var (left, top) = (((int)_width - w) / 2, ((int)_height - h) / 2);
        var whole = new Rect { Right = (int)_width, Bottom = (int)_height };
        var place = new Rect { Left = left, Top = top, Right = left + w, Bottom = top + h };
        var black = stackalloc float[4] { 0, 0, 0, 1 };
        uint rgb = 2u << 4, hd = 1u << 2 | 1u << 4; // RGB with all 256 steps; BT.709 with 16 to 235
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, Rect*, void>)vtbl[13])(context, _processor, 1, &whole);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, float*, void>)vtbl[14])(context, _processor, 0, black);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint*, void>)vtbl[15])(context, _processor, &hd);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, void>)vtbl[27])(context, _processor, 0, 0);          // whole pictures, not every second line
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint*, void>)vtbl[28])(context, _processor, 0, &rgb);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, Rect*, void>)vtbl[31])(context, _processor, 0, 1, &place);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, void>)vtbl[37])(context, _processor, 0, 0);           // the driver changes nothing by itself
    }

    public void Dispose()
    {
        Com.Release(ref _processor);
        Com.Release(ref _enumerator);
        if (_allocator != 0) ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(_allocator)[4])(_allocator);
        Com.Release(ref _allocator);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    /// <summary>D3D11_VIDEO_PROCESSOR_CONTENT_DESC</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Content
    {
        public uint FrameFormat, InputRateNumber, InputRateDivisor, InputWidth, InputHeight, OutputRateNumber, OutputRateDivisor, OutputWidth, OutputHeight, Usage;
    }

    /// <summary>D3D11_VIDEO_PROCESSOR_STREAM</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Stream
    {
        public int Enable;
        public uint OutputIndex, InputFrameOrField, PastFrames, FutureFrames;
        public IntPtr PastSurfaces, InputSurface, FutureSurfaces, PastSurfacesRight, InputSurfaceRight, FutureSurfacesRight;
    }
}
