using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Matsne.Setup;

/// <summary>Windows' own shield, which stands on every button after which Windows asks for permission.</summary>
public static class ShieldIcon
{
    private const uint Shield = 77, WithIcon = 0x100;

    /// <summary>Null when Windows gives none: then the button has only its text.</summary>
    public static ImageSource? Image { get; } = Load();

    private static ImageSource? Load()
    {
        var info = new StockIcon { Size = Marshal.SizeOf<StockIcon>() };
        if (SHGetStockIconInfo(Shield, WithIcon, ref info) != 0) return null;
        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally
        {
            DestroyIcon(info.Icon);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StockIcon
    {
        public int Size;
        public IntPtr Icon;
        public int SystemIndex, IconIndex;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Path;
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetStockIconInfo(uint id, uint flags, ref StockIcon info);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
}
