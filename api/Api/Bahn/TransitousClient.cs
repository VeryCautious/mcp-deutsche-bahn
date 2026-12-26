using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Api.Bahn;

/// <summary>Eine Antwort mit dem Zeitpunkt, zu dem sie abgerufen wurde.</summary>
public sealed record Abruf<T>(T Daten, DateTimeOffset Stand);

/// <summary>
/// Einziger Weg nach draußen: Cache, dann <see cref="BahnDrossel"/>, dann genau ein HTTP-Aufruf ohne
/// Wiederholung. Nutzungsregeln: https://transitous.org/api/
/// </summary>
public sealed partial class TransitousClient(
    IHttpClientFactory httpClients,
    BahnDrossel drossel,
    BahnCache cache,
    TimeProvider time,
    IOptions<BahnOptions> options,
    ILogger<TransitousClient> logger)
{
    public const string HttpClientName = "transitous";
    public static readonly TimeSpan CacheBahnhoefe = TimeSpan.FromDays(1);
    public static readonly TimeSpan CacheLive = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan CacheVorschau = TimeSpan.FromHours(6);

    private static readonly string Version = typeof(TransitousClient).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version ?? "1.0";

    public Task<Abruf<IReadOnlyList<Treffer>>> BahnhoefeAsync(string text, CancellationToken cancellationToken)
    {
        var suche = text.Trim().ToLowerInvariant();
        var pfad = $"api/v1/geocode?text={Uri.EscapeDataString(suche)}&type=STOP&mode=RAIL&language=de&numResults=8";
        return HolenAsync<IReadOnlyList<Treffer>>(pfad, CacheBahnhoefe, cancellationToken);
    }

    public Task<Abruf<Plan>> VerbindungenAsync(string vonId, string nachId, DateTimeOffset ab, int fensterMinuten, CancellationToken cancellationToken)
    {
        // REALTIME_ANNOTATION_ONLY sucht im Sollfahrplan und trägt Echtzeit nur ein. Mit dem Standard
        // REALTIME fehlten ausgefallene Züge ohne Hinweis.
        var zeit = ab.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:00Z", CultureInfo.InvariantCulture);
        var pfad = $"api/v6/plan?fromPlace={Uri.EscapeDataString(vonId)}&toPlace={Uri.EscapeDataString(nachId)}" +
            $"&time={Uri.EscapeDataString(zeit)}&searchWindow={fensterMinuten * 60}&transitModes=RAIL&directModes=" +
            "&realtimeMode=REALTIME_ANNOTATION_ONLY&detailedTransfers=false&language=de";
        var dauer = ab > time.GetUtcNow().AddDays(1) ? CacheVorschau : CacheLive;
        return HolenAsync<Plan>(pfad, dauer, cancellationToken);
    }

    private Task<Abruf<T>> HolenAsync<T>(string pfad, TimeSpan dauer, CancellationToken cancellationToken)
    {
        var kontakt = options.Value.Kontakt;
        if (kontakt.Length == 0)
        {
            throw new BahnException("Der Server ist noch nicht fertig eingerichtet: Bahn__Kontakt fehlt in project.yaml. Transitous verlangt eine Kontaktangabe.");
        }

        return cache.HolenAsync(pfad, dauer, () => AbrufenAsync<T>(pfad, kontakt), cancellationToken);
    }

    // Ohne Token der anfragenden Person: Mehrere können auf dasselbe Ergebnis warten. Die Dauer
    // begrenzen MaxWarten der Drossel und der Timeout des HttpClient.
    private async Task<Abruf<T>> AbrufenAsync<T>(string pfad, string kontakt)
    {
        await drossel.BelegenAsync(CancellationToken.None);
        try
        {
            using var http = httpClients.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, pfad);
            request.Headers.TryAddWithoutValidation("User-Agent", $"mcp-deutsche-bahn/{Version} ({kontakt})");
            using var response = await http.SendAsync(request, CancellationToken.None);
            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                // Unsere Frage war falsch, der Dienst ist gesund: keine Pause.
                drossel.Erfolg();
                throw UngueltigeAnfrage(await response.Content.ReadAsStringAsync(CancellationToken.None));
            }

            if (!response.IsSuccessStatusCode)
            {
                throw Gescheitert(response);
            }

            var daten = await response.Content.ReadFromJsonAsync<T>(JsonSerializerOptions.Web, CancellationToken.None)
                ?? throw new JsonException("Leere Antwort.");
            drossel.Erfolg();
            return new Abruf<T>(daten, time.GetUtcNow());
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            var pause = drossel.Fehler(abgelehnt: false);
            LogFehler(ex.GetType().Name, pause);
            throw new BahnException("Der Fahrplandienst Transitous antwortet gerade nicht oder nicht verständlich. Bitte in einigen Minuten erneut versuchen.", ex);
        }
    }

    private BahnException Gescheitert(HttpResponseMessage response)
    {
        var abgelehnt = response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
        var retryAfter = response.Headers.RetryAfter is { } header ? header.Delta ?? (header.Date - time.GetUtcNow()) : null;
        var pause = drossel.Fehler(abgelehnt, retryAfter);
        LogFehler($"HTTP {(int)response.StatusCode}", pause);
        return new BahnException($"Der Fahrplandienst Transitous antwortet mit HTTP {(int)response.StatusCode}. Die Abfragen pausieren etwa {Math.Ceiling(pause.TotalMinutes):0} Minuten.");
    }

    private static BahnException UngueltigeAnfrage(string antwort)
    {
        var zeitraum = ZeitraumRegex().Match(antwort);
        return new BahnException(zeitraum.Success
            ? $"Für diesen Tag gibt es noch keinen oder keinen Fahrplan mehr. Geladen ist der Zeitraum ab {zeitraum.Groups[1].Value} bis vor {zeitraum.Groups[2].Value}."
            : "Der Fahrplandienst versteht die Anfrage nicht. Eine Kennung aus bahnhof_suchen kann veraltet sein; dann den Bahnhof neu suchen.");
    }

    // Nur Art des Fehlers und Pause: Start, Ziel und Zeit wären Bewegungsdaten einer Person.
    [LoggerMessage(Level = LogLevel.Warning, Message = "Transitous: {Fehler}, Abfragen pausieren {Pause}.")]
    private partial void LogFehler(string fehler, TimeSpan pause);

    [GeneratedRegex(@"outside of loaded timetable window \[(\d{4}-\d{2}-\d{2})[^,]*, (\d{4}-\d{2}-\d{2})")]
    private static partial Regex ZeitraumRegex();
}
