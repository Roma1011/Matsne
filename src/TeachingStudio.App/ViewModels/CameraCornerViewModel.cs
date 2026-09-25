using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using TeachingStudio.App.Mvvm;
using TeachingStudio.Core.Obs;
using TeachingStudio.Core.Studio;

namespace TeachingStudio.App.ViewModels;

/// <summary>
/// Where the camera corner is, how large, and in which shape, with one click each while students watch. All scenes
/// share it, so the teacher does not jump about when the scene changes.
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
            Corners.Add(new ToolChoice(name, at, new AsyncCommand(() => PlaceAsync(at, SizeNow), _main.OnError, () => _main.IsStudioReady)));
        for (var i = 0; i < Sizes.Length; i++)
        {
            var size = i;
            SizeChoices.Add(new ToolChoice(Sizes[i].Name, i, new AsyncCommand(() => PlaceAsync(CornerNow, size), _main.OnError, () => _main.IsStudioReady)));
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
    private int CornerNow => (Now.X + Now.W / 2 > Canvas.W / 2 ? 1 : 0) + (Now.Y + Now.H / 2 > Canvas.H / 2 ? 2 : 0);
    private int SizeNow => Enumerable.Range(0, Sizes.Length).MinBy(i => Math.Abs(Sizes[i].Height * Grown(_studio.Config.CameraShape) - Now.H));

    /// <summary>A circle of a rectangle's height shows a much smaller face: it is made a little taller.</summary>
    private static double Grown(CameraShape shape) => shape == CameraShape.Circle ? 1.2 : 1;

    internal static Box BoxOf(int corner, int size, CameraShape shape, double canvasWidth, double canvasHeight)
    {
        var h = Math.Round(Sizes[size].Height * Grown(shape));
        var w = shape == CameraShape.Circle ? h : Math.Round(h * 16 / 9);
        return new Box(corner % 2 == 0 ? Side : canvasWidth - Side - w, corner < 2 ? Top : canvasHeight - Bottom - h, w, h);
    }

    private async Task PlaceAsync(int corner, int size)
    {
        await _studio.SetCameraCornersAsync(BoxOf(corner, size, _studio.Config.CameraShape, Canvas.W, Canvas.H));
        Refresh();
        _main.Cards.ShowAgain();
    }

    private async Task ShapeAsync(CameraShape shape)
    {
        var (corner, size) = (CornerNow, SizeNow);
        _studio.Config.CameraShape = shape;
        await PlaceAsync(corner, size);
    }

    public void Refresh()
    {
        foreach (var c in Corners) c.IsActive = (int)c.Value == CornerNow;
        foreach (var s in SizeChoices) s.IsActive = (int)s.Value == SizeNow;
        foreach (var s in Shapes) s.IsActive = (int)s.Value == (int)_studio.Config.CameraShape;
    }
}
