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
/// there with the mouse (<see cref="Views.CameraDrag"/>). All scenes share it, so the teacher does not jump about when the scene changes.
/// </summary>
public sealed class CameraCornerViewModel : ObservableObject
{
    /// <summary>Distance from the sides; from the top more, so the buttons of a full-screen window stay in view.</summary>
    private const double Side = 8, Top = 90, Bottom = 40;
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
            Corners.Add(new ToolChoice(name, at, new AsyncCommand(() => PlaceAsync(BoxOf(at, SizeNow, _studio.Config.CameraShape, Canvas.W, Canvas.H)), _main.OnError, () => _main.IsStudioReady)));
        for (var i = 0; i < Sizes.Length; i++)
        {
            var size = i;
            SizeChoices.Add(new ToolChoice(Sizes[i].Name, i, new AsyncCommand(() => PlaceAsync(Resized(size, _studio.Config.CameraShape), CornerNow is null), _main.OnError, () => _main.IsStudioReady)));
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
        return Enumerable.Range(0, Sizes.Length).Select(size => BoxOf(corner, size, shape, canvasWidth, canvasHeight))
            .Any(b => Math.Abs(b.X - box.X) < 2 && Math.Abs(b.Y - box.Y) < 2 && Math.Abs(b.H - box.H) < 2) ? corner : null;
    }

    private int SizeNow => Enumerable.Range(0, Sizes.Length).MinBy(i => Math.Abs(Sizes[i].Height * Grown(_studio.Config.CameraShape) - Now.H));

    /// <summary>A circle of a rectangle's height shows a much smaller face: it is made a little taller.</summary>
    private static double Grown(CameraShape shape) => shape == CameraShape.Circle ? 1.2 : 1;

    internal static Box BoxOf(int corner, int size, CameraShape shape, double canvasWidth, double canvasHeight)
    {
        var h = Math.Round(Sizes[size].Height * Grown(shape));
        var w = shape == CameraShape.Circle ? h : Math.Round(h * 16 / 9);
        return new Box(corner % 2 == 0 ? Side : canvasWidth - Side - w, corner < 2 ? Top : canvasHeight - Bottom - h, w, h);
    }

    /// <summary>The camera in another size: in its corner, or around the middle of the place it was put.</summary>
    private Box Resized(int size, CameraShape shape)
    {
        var to = BoxOf(CornerNow ?? 0, size, shape, Canvas.W, Canvas.H);
        return CornerNow is not null ? to : Inside(to with { X = Now.X + (Now.W - to.W) / 2, Y = Now.Y + (Now.H - to.H) / 2 });
    }

    /// <summary>The nearest place where all of the camera is in the picture.</summary>
    public Box Inside(Box box) => box with
    {
        X = Math.Round(Math.Clamp(box.X, 0, Math.Max(0, Canvas.W - box.W))),
        Y = Math.Round(Math.Clamp(box.Y, 0, Math.Max(0, Canvas.H - box.H))),
    };

    /// <summary>Where viewers see the camera now; null while they don't.</summary>
    public Box? Shown =>
        _main.LiveCameraOn && _main.IsStudioReady && _studio.LiveScene is { } scene &&
        scene.Items.FirstOrDefault(i => i.CameraCorner && scene.IsItemVisible(i)) is { } item && _studio.Config.FindSource(item.SourceId) is { Enabled: true }
            ? scene.PlacementOf(item)
            : null;

    /// <summary>Viewers see the camera move along. (With OBS it moves when it is put down.)</summary>
    public void Drag(Box from, Box to) => _main.Compositor.ShiftCamera(to.X - from.X, to.Y - from.Y);

    /// <summary>Puts the camera down, in every scene, and remembers the place.</summary>
    public async Task DropAsync(Box box)
    {
        try { await PlaceAsync(box, byHand: true); }
        catch (Exception ex) { _main.OnError(ex); }
        finally { _main.Compositor.ShiftCamera(0, 0); }
    }

    private async Task PlaceAsync(Box box, bool byHand = false)
    {
        await _studio.SetCameraCornersAsync(box, byHand);
        Refresh();
        _main.Cards.ShowAgain();
    }

    private async Task ShapeAsync(CameraShape shape)
    {
        var (box, byHand) = (Resized(SizeNow, shape), CornerNow is null);
        _studio.Config.CameraShape = shape;
        await PlaceAsync(box, byHand);
    }

    public void Refresh()
    {
        foreach (var c in Corners) c.IsActive = (int)c.Value == CornerNow;
        foreach (var s in SizeChoices) s.IsActive = (int)s.Value == SizeNow;
        foreach (var s in Shapes) s.IsActive = (int)s.Value == (int)_studio.Config.CameraShape;
    }
}
