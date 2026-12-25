using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace Matsne.Setup;

/// <summary>What OBS's virtual camera shows in a meeting while OBS is closed.</summary>
public enum CameraPicture { Matsne, Original }

/// <summary>
/// Puts Matsne's bird in place of OBS's logo in OBS's virtual camera, and back. The picture is a file in the folder of
/// OBS, which belongs to all accounts on the computer, so Windows asks for permission first. OBS's own picture stays
/// beside it.
/// </summary>
public static class VirtualCameraPicture
{
    private const string PictureName = "placeholder.png";
    private const string KeptName = "placeholder-obs.png";
    /// <summary>Stands in Matsne's picture as a text of the PNG, so that every later Setup knows it as Matsne's.</summary>
    private const string Mark = "Matsne camera picture";
    /// <summary>Windows' error when the question for permission is answered with No.</summary>
    private const int Cancelled = 1223;

    /// <summary>The folder of OBS's virtual camera, or null when it is not on this computer.</summary>
    public static string? FindFolder()
    {
        // Only what is registered for the whole computer: with administrator rights, Setup must not follow an entry any program can make.
        using var camera = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Classes\CLSID\{A3FCE0F5-3493-419F-958A-ABA1250EC20B}\InprocServer32");
        return camera?.GetValue("") is string module && Path.GetDirectoryName(module) is { } folder && File.Exists(Path.Combine(folder, PictureName))
            ? folder
            : null;
    }

    /// <summary>True when there is such a camera and this is its picture.</summary>
    public static bool Shows(CameraPicture picture, string? folder)
    {
        try
        {
            if (folder is null) return false;
            var isMatsne = Encoding.ASCII.GetString(File.ReadAllBytes(Path.Combine(folder, PictureName))).Contains(Mark);
            return isMatsne == (picture is CameraPicture.Matsne);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Changes the picture. Null when it is done, otherwise why it is not.</summary>
    /// <param name="mayAsk">Whether Windows may ask for permission when this account has none.</param>
    public static string? Change(CameraPicture picture, string folder, bool mayAsk)
    {
        if (Shows(picture, folder)) return null;
        try
        {
            if (picture is CameraPicture.Matsne) PutMatsne(folder);
            else PutBackOriginal(folder);
            return null;
        }
        catch (UnauthorizedAccessException) when (mayAsk)
        {
            return ChangeWithPermission(picture, folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    // ------------------------------------------------------------------ small helpers

    private static void PutMatsne(string folder)
    {
        var shown = Path.Combine(folder, PictureName);
        // An update of OBS may have brought a new picture of its own: the one that is there now is kept.
        File.Copy(shown, Path.Combine(folder, KeptName), overwrite: true);
        using var matsne = typeof(VirtualCameraPicture).Assembly.GetManifestResourceStream("matsne-camera.png")!;
        using var file = File.Create(shown);
        matsne.CopyTo(file);
    }

    private static void PutBackOriginal(string folder)
    {
        var kept = Path.Combine(folder, KeptName);
        File.Copy(kept, Path.Combine(folder, PictureName), overwrite: true);
        File.Delete(kept);
    }

    /// <summary>Starts this Setup once more, only for the picture and with administrator rights: Windows asks first.</summary>
    private static string? ChangeWithPermission(CameraPicture picture, string folder)
    {
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!, $"/camerapicture={picture}") { UseShellExecute = true, Verb = "runas" };
            using var setup = Process.Start(start);
            setup?.WaitForExit();
            return Shows(picture, folder) ? null : "The file could not be changed.";
        }
        catch (Win32Exception ex)
        {
            return ex.NativeErrorCode == Cancelled ? "Permission was not given." : ex.Message;
        }
    }
}

/// <summary>
/// The box in Setup for the picture of OBS's camera. It shows what is there now, so the picture changes, and Windows
/// asks for permission, only when someone ticks or unticks it.
/// </summary>
public sealed class CameraChoice
{
    private readonly bool _showsMatsne;

    /// <param name="folder">The folder of OBS's virtual camera, or null when it is not on this computer.</param>
    public CameraChoice(string? folder)
    {
        Folder = folder;
        WantsMatsne = _showsMatsne = VirtualCameraPicture.Shows(CameraPicture.Matsne, folder);
    }

    public string? Folder { get; }
    public bool WantsMatsne { get; set; }

    /// <summary>The picture that was chosen, or null when it stays as it is.</summary>
    public CameraPicture? Change => WantsMatsne == _showsMatsne ? null : WantsMatsne ? CameraPicture.Matsne : CameraPicture.Original;
}
