using System.Windows;

namespace TeachingStudio.Live;

public static class Program
{
    [STAThread]
    public static int Main()
    {
        var app = new Application { ThemeMode = ThemeMode.Dark, ShutdownMode = ShutdownMode.OnMainWindowClose };
        return app.Run(new ControlWindow());
    }
}
