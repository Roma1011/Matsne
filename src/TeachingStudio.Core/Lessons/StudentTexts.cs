using System.Globalization;
using System.Runtime.InteropServices;
using TeachingStudio.Core.Alerts;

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
    /// <summary>What viewers read when somebody follows, subscribes and the like.</summary>
    public AlertTexts Alerts { get; init; } = AlertTexts.English;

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
            "რა გავიარეთ", "სურათები", "ბმულები", "ჩანიშვნები", "წთ")
        {
            Alerts = new("შემოგვიერთდა", "გამოიწერა არხი", "უკვე {n} თვეა გამომწერია", "გააჩუქა გამოწერა|გააჩუქა {n} გამოწერა", "გამოგზავნა {n} ბიტი", "მოგვიყვანა {n} მაყურებელი",
                "არხის წევრი გახდა", "უკვე {n} თვეა არხის წევრია", "გააჩუქა წევრობა|გააჩუქა {n} წევრობა", "გამოგზავნა {money}", "ვიღაცამ"),
        },
        new("de", "Deutsch",
            "Pause", "Weiter um {time}", "Gleich geht es weiter",
            "Verbleibende Zeit", "Die Zeit ist um", "Scannen oder öffnen", "Du bist dran",
            "Was wir gemacht haben", "Bilder", "Links", "Notizen", "Min.")
        {
            Alerts = new("folgt jetzt", "hat abonniert", "ist seit 1 Monat dabei|ist seit {n} Monaten dabei", "hat ein Abo verschenkt|hat {n} Abos verschenkt", "hat {n} Bits geschickt", "kommt mit einem Zuschauer vorbei|kommt mit {n} Zuschauern vorbei",
                "ist jetzt Kanalmitglied", "ist seit 1 Monat Mitglied|ist seit {n} Monaten Mitglied", "hat eine Mitgliedschaft verschenkt|hat {n} Mitgliedschaften verschenkt", "hat {money} geschickt", "Jemand"),
        },
        new("es", "Español",
            "Descanso", "Volvemos a las {time}", "Empezamos enseguida",
            "Tiempo restante", "Se acabó el tiempo", "Escanea o abre", "Te toca",
            "Lo que hemos visto", "Imágenes", "Enlaces", "Notas", "min")
        {
            Alerts = new("ahora sigue el canal", "se ha suscrito", "lleva 1 mes en el canal|lleva {n} meses en el canal", "ha regalado una suscripción|ha regalado {n} suscripciones", "ha enviado 1 bit|ha enviado {n} bits", "llega con 1 espectador|llega con {n} espectadores",
                "ya es miembro del canal", "es miembro desde hace 1 mes|es miembro desde hace {n} meses", "ha regalado una membresía|ha regalado {n} membresías", "ha enviado {money}", "Alguien"),
        },
        new("fr", "Français",
            "Pause", "Reprise à {time}", "Nous reprenons tout de suite",
            "Temps restant", "Le temps est écoulé", "Scannez ou ouvrez", "À vous",
            "Ce que nous avons vu", "Images", "Liens", "Notes", "min")
        {
            Alerts = new("suit maintenant la chaîne", "vient de s’abonner", "est là depuis 1 mois|est là depuis {n} mois", "a offert un abonnement|a offert {n} abonnements", "a envoyé 1 bit|a envoyé {n} bits", "arrive avec 1 spectateur|arrive avec {n} spectateurs",
                "a rejoint les membres de la chaîne", "est membre depuis 1 mois|est membre depuis {n} mois", "a offert une souscription|a offert {n} souscriptions", "a envoyé {money}", "Quelqu’un"),
        },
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
