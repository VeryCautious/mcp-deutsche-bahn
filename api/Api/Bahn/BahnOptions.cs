using System.Text.RegularExpressions;

namespace Api.Bahn;

/// <summary>
/// Einstellungen aus project.yaml (settings, Bahn__*). Die Grenzen gegen Überlast stehen bewusst
/// nicht hier, sondern fest in <see cref="BahnDrossel"/>: Eine Einstellung soll sie nicht aushebeln.
/// </summary>
public sealed partial class BahnOptions
{
    public const string Section = "Bahn";

    /// <summary>
    /// Kontakt für die Betreiber von Transitous (E-Mail-Adresse oder https-Adresse), geht mit jeder
    /// Anfrage im User-Agent hinaus. Ihre Nutzungsregeln verlangen ihn; ohne ihn fragt die App nichts ab.
    /// </summary>
    public string Kontakt { get; set; } = "";

    /// <summary>Zeitzone für Eingaben und Ausgaben der Werkzeuge.</summary>
    public string Zeitzone { get; set; } = "";

    public static bool IstKontaktGueltig(string kontakt) => kontakt.Length == 0 || KontaktRegex().IsMatch(kontakt);

    [GeneratedRegex(@"\A([^\s()@]+@[^\s()@]+\.[^\s()@]+|https://[^\s()]+)\z")]
    private static partial Regex KontaktRegex();
}
