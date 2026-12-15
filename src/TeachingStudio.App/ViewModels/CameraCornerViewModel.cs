using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using TeachingStudio.App.Mvvm;
using TeachingStudio.Core.Obs;
using TeachingStudio.Core.Studio;

namespace TeachingStudio.App.ViewModels;

/// <summary>
/// Where the camera is, how large, and in which shape, with one click each while viewers watch; or at any place, dragged
/// there, and made larger or smaller by its edges, with the mouse (<see cref="Views.CameraDrag"/>). All scenes share it, so nobody
/// jumps about when the scene changes.
/// </summary>
public sealed class CameraCornerViewModel : ObservableObject
{
    /// <summary>Distance from the sides; from the top more, so the buttons of a full-screen window stay in view.</summary>
    private const double Side = 8, Top = 90, Bottom = 40;
    /// <summary>The smallest camera the mouse makes: a face can still be seen, and it can still be taken in the panel.</summary>
    internal const double MinHeight = 96;
    private static readonly (string Name, double Height)[] Sizes = [("Small", 171), ("Medium", 234), ("Large", 306)];

    private readonly MainViewModel _main;
    private readonly StudioController _studio;
    private bool _isOpen;

    public CameraCornerViewModel(MainViewModel main)
    {
        _main = main;
        _studio = main.Studio;
        ToggleOpenCommand = new RelayCommand(() => IsOpen = !IsOpen);
        // Corners by number: 0 top left, 1 top right, 2 bottom left, 3 bottom right.
        foreach (var (name, at) in new[] { ("Top left", 0), ("Top right", 1), ("Bottom left", 2), ("Bottom right", 3) })
            Corners.Add(new ToolChoice(name, at, new AsyncCommand(() => PlaceAsync(InCorner(at, HeightNow, _studio.Config.CameraShape, Canvas.W, Canvas.H)), _main.OnError, () => _main.IsStudioReady)));
        for (var i = 0; i < Sizes.Length; i++)
        {
            var size = i;
            SizeChoices.Add(new ToolChoice(Sizes[i].Name, i, new AsyncCommand(() => PlaceAsync(Resized(Sizes[size].Height, _studio.Config.CameraShape), CornerNow is null), _main.OnError, () => _main.IsStudioReady)));
        }
        foreach (var shape in Enum.GetValues<CameraShape>())
            Shapes.Add(new ToolChoice(shape.ToString(), (int)shape, new AsyncCommand(() => ShapeAsync(shape), _main.OnError, () => _main.IsStudioReady)));
        Refresh();
    }

    public ObservableCollection<ToolChoice> Corners { get; } = [];
    public ObservableCollection<ToolChoice> SizeChoices { get; } = [];
    public ObservableCollection<ToolChoice> Shapes { get; } = [];

    /// <summary>The row with these choices is open.</summary>
    public bool IsOpen { get => _isOpen; set => Set(ref _isOpen, value); }
    public ICommand ToggleOpenCommand { get; }

    private Box Now => _studio.CameraCorner ?? StudioDefaults.CameraCornerBox;
    private (double W, double H) Canvas => (_studio.Config.Canvas.Width, _studio.Config.Canvas.Height);
    public Size CanvasSize => new(Canvas.W, Canvas.H);

    /// <summary>The corner the camera is in; null when it was put anywhere else.</summary>
    private int? CornerNow => CornerOf(Now, _studio.Config.CameraShape, Canvas.W, Canvas.H);

    internal static int? CornerOf(Box box, CameraShape shape, double canvasWidth, double canvasHeight)
    {
        var corner = (box.X + box.W / 2 > canvasWidth / 2 ? 1 : 0) + (box.Y + box.H / 2 > canvasHeight / 2 ? 2 : 0);
        var there = InCorner(corner, box.H / Grown(shape), shape, canvasWidth, canvasHeight);
        return Math.Abs(there.X - box.X) < 2 && Math.Abs(there.Y - box.Y) < 2 && Math.Abs(there.W - box.W) < 2 ? corner : null;
    }

    /// <summary>How tall the camera is, before a circle is made taller.</summary>
    private double HeightNow => Now.H / Grown(_studio.Config.CameraShape);

    /// <summary>A circle of a rectangle's height shows a much smaller face: it is made a little taller.</summary>
    private static double Grown(CameraShape shape) => shape == CameraShape.Circle ? 1.2 : 1;

    private static double Aspect(CameraShape shape) => shape == CameraShape.Circle ? 1 : 16.0 / 9;

    internal static Box BoxOf(int corner, int size, CameraShape shape, double canvasWidth, double canvasHeight) =>
        InCorner(corner, Sizes[size].Height, shape, canvasWidth, canvasHeight);

    private static Box InCorner(int corner, double height, CameraShape shape, double canvasWidth, double canvasHeight)
    {
        var h = Math.Round(Math.Min(height * Grown(shape), Math.Min(canvasHeight, canvasWidth / Aspect(shape))));
        var w = Math.Round(h * Aspect(shape));
        return Inside(new Box(corner % 2 == 0 ? Side : canvasWidth - Side - w, corner < 2 ? Top : canvasHeight - Bottom - h, w, h), canvasWidth, canvasHeight);
    }

    /// <summary>The camera in another size: in its corner, or around the middle of the place it was put.</summary>
    private Box Resized(double height, CameraShape shape)
    {
        var to = InCorner(CornerNow ?? 0, height, shape, Canvas.W, Canvas.H);
        return CornerNow is not null ? to : Inside(to with { X = Now.X + (Now.W - to.W) / 2, Y = Now.Y + (Now.H - to.H) / 2 });
    }

    /// <summary>The nearest place where all of the camera is in the picture.</summary>
    public Box Inside(Box box) => Inside(box, Canvas.W, Canvas.H);

    internal static Box Inside(Box box, double canvasWidth, double canvasHeight) => box with
    {
        X = Math.Round(Math.Clamp(box.X, 0, Math.Max(0, canvasWidth - box.W))),
        Y = Math.Round(Math.Clamp(box.Y, 0, Math.Max(0, canvasHeight - box.H))),
    };

    /// <summary>The camera is a circle, so its edge is not the edge of its box.</summary>
    public bool IsRound => _studio.Config.CameraShape == CameraShape.Circle;

    /// <summary>The camera after one of its edges or corners was pulled this far (<see cref="Stretch"/>).</summary>
    public Box Stretched(Box from, int gripX, int gripY, double x, double y)
    {
        var aspect = Aspect(_studio.Config.CameraShape);
        // A box typed in the source manager can have other proportions, and keeps them.
        if (Math.Abs(from.W - from.H * aspect) > 2) aspect = from.W / from.H;
        return Stretch(from, gripX, gripY, x, y, aspect, Canvas.W, Canvas.H);
    }

    /// <summary>
    /// Makes the camera larger or smaller in the same proportions. The edge or corner opposite the pulled one stays where
    /// it is, and all of the camera stays in the picture.
    /// </summary>
    /// <param name="gripX">-1 for the left edge, 1 for the right one, 0 for neither.</param>
    /// <param name="gripY">-1 for the top edge, 1 for the bottom one, 0 for neither; a corner has both.</param>
    /// <param name="minHeight">It gets no smaller than this.</param>
    internal static Box Stretch(Box from, int gripX, int gripY, double x, double y, double aspect, double canvasWidth, double canvasHeight, double minHeight = MinHeight)
    {
        var (wider, taller) = (gripX * x, gripY * y);
        var width = gripX == 0 ? (from.H + taller) * aspect
            : gripY == 0 ? from.W + wider
            : from.W * (1 + (wider * from.W + taller * from.H) / (from.W * from.W + from.H * from.H)); // the corner follows the mouse along the diagonal
        var room = Math.Min(canvasWidth, canvasHeight * aspect);
        if (gripX != 0) room = Math.Min(room, gripX > 0 ? canvasWidth - from.X : from.X + from.W);
        if (gripY != 0) room = Math.Min(room, (gripY > 0 ? canvasHeight - from.Y : from.Y + from.H) * aspect);
        width = Math.Max(Math.Min(width, room), Math.Min(minHeight * aspect, room));
        var (w, h) = (Math.Round(width), Math.Round(width / aspect));
        return Inside(new Box(
            gripX > 0 ? from.X : gripX < 0 ? from.X + from.W - w : from.X + (from.W - w) / 2,
            gripY > 0 ? from.Y : gripY < 0 ? from.Y + from.H - h : from.Y + (from.H - h) / 2, w, h), canvasWidth, canvasHeight);
    }

    /// <summary>Where viewers see the camera now; null while they don't.</summary>
    public Box? Shown =>
        _main.LiveCameraOn && _main.IsStudioReady && _studio.LiveScene is { } scene &&
        scene.Items.FirstOrDefault(i => i.CameraCorner && scene.IsItemVisible(i)) is { } item && _studio.Config.FindSource(item.SourceId) is { Enabled: true }
            ? scene.PlacementOf(item)
            : null;

    /// <summary>Viewers see the camera move and grow along. (With OBS it changes when the mouse lets go.)</summary>
    public void Drag(Box from, Box to) => _main.Compositor.ShowCameraAt(from, to);

    /// <summary>Puts the camera down, in every scene, and remembers the place.</summary>
    public async Task DropAsync(Box box)
    {
        try { await PlaceAsync(box, byHand: true); }
        catch (Exception ex) { _main.OnError(ex); }
        finally { _main.Compositor.ShowCameraInPlace(); }
    }

    private async Task PlaceAsync(Box box, bool byHand = false)
    {
        await _studio.SetCameraCornersAsync(box, byHand);
        Refresh();
        _main.Cards.ShowAgain();
    }

    private async Task ShapeAsync(CameraShape shape)
    {
        var (box, byHand) = (Resized(HeightNow, shape), CornerNow is null);
        _studio.Config.CameraShape = shape;
        await PlaceAsync(box, byHand);
    }

    public void Refresh()
    {
        foreach (var c in Corners) c.IsActive = (int)c.Value == CornerNow;
        foreach (var s in SizeChoices) s.IsActive = Math.Abs(Sizes[(int)s.Value].Height - HeightNow) < 1; // none after the mouse made another size
        foreach (var s in Shapes) s.IsActive = (int)s.Value == (int)_studio.Config.CameraShape;
    }
}
