using System.Globalization;
using System.Runtime.InteropServices;

namespace TeachingStudio.Core.Lessons;

/// <summary>
/// The words ShowBright itself puts in front of viewers (break, timer, summary), in the viewers' language.
/// The panel's own language is another matter: it is for whoever presents.
/// </summary>
public sealed record StudentTexts(
    string Code, string Language,
    string BreakTitle, string BreakNote, string BreakOver,
    string TimerTitle, string TimerOver,
    string LinkTitle, string PickTitle,
    string SummaryPlan, string SummaryPictures, string SummaryLinks, string SummaryMessages, string SummaryMinutes)
{
    public static readonly StudentTexts English = new("en", "English",
        "Break", "Back at {time}", "We are about to start",
        "Time left", "Time is up", "Scan or open", "Your turn",
        "What we covered", "Pictures", "Links", "Notes", "min");

    public static readonly IReadOnlyList<StudentTexts> All =
    [
        English,
        new("ka", "ქართული",
            "შესვენება", "დავბრუნდებით {time}-ზე", "ახლავე ვიწყებთ",
            "დარჩენილი დრო", "დრო ამოიწურა", "დაასკანერე ან გახსენი", "შენი ჯერია",
            "რა გავიარეთ", "სურათები", "ბმულები", "ჩანიშვნები", "წთ"),
        new("de", "Deutsch",
            "Pause", "Weiter um {time}", "Gleich geht es weiter",
            "Verbleibende Zeit", "Die Zeit ist um", "Scannen oder öffnen", "Du bist dran",
            "Was wir gemacht haben", "Bilder", "Links", "Notizen", "Min."),
        new("es", "Español",
            "Descanso", "Volvemos a las {time}", "Empezamos enseguida",
            "Tiempo restante", "Se acabó el tiempo", "Escanea o abre", "Te toca",
            "Lo que hemos visto", "Imágenes", "Enlaces", "Notas", "min"),
        new("fr", "Français",
            "Pause", "Reprise à {time}", "Nous reprenons tout de suite",
            "Temps restant", "Le temps est écoulé", "Scannez ou ouvrez", "À vous",
            "Ce que nous avons vu", "Images", "Liens", "Notes", "min"),
    ];

    public static StudentTexts For(string? code) =>
        All.FirstOrDefault(t => t.Code.Equals(code, StringComparison.OrdinalIgnoreCase)) ?? English;

    /// <summary>The language of the viewers of this computer: the country set in Windows, else Windows' own language.</summary>
    public static StudentTexts Detect() => ForCountry(HomeCountry(), CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);

    /// <summary>
    /// The country goes first: Windows is in English on many computers in Georgia, and the viewers are not. Countries
    /// with more than one language, or one not in the list, take Windows' language.
    /// </summary>
    public static StudentTexts ForCountry(string? country, string windowsLanguage) => country?.ToUpperInvariant() switch
    {
        "GE" => For("ka"),
        "DE" or "AT" => For("de"),
        "ES" or "MX" or "AR" or "CO" or "CL" or "PE" => For("es"),
        "FR" => For("fr"),
        _ => For(windowsLanguage),
    };

    private static string? HomeCountry()
    {
        var name = new char[16];
        var length = GetUserDefaultGeoName(name, name.Length);
        return length > 1 ? new string(name, 0, length - 1) : null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetUserDefaultGeoName([Out] char[] name, int count);
}
