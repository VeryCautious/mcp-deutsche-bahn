using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using Api.Bahn;
using Bfs.Seed.Auth;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;

namespace Api.Mcp;

/// <summary>Fahrplanauskunft für den MCP-Endpunkt. Nur Lesen, Daten von Transitous.</summary>
[McpServerToolType]
[RequireCapability(Capability)]
public sealed partial class FahrplanTools(TransitousClient transitous, TimeProvider time, IOptions<BahnOptions> options)
{
    public const string Capability = "fahrplan.read";
    public const int MinFenster = 30;
    public const int MaxFenster = 360;
    private const string Quelle = "Transitous, Quellen und Lizenzen: https://transitous.org/sources/ (u. a. DELFI, OpenStreetMap-Mitwirkende)";

    private readonly TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.Zeitzone);

    [McpServerTool(Name = "verbindungen_suchen", ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("Zugverbindungen zwischen zwei Bahnhöfen ab einem Zeitpunkt, mit Abfahrts- und Ankunftszeit, Gleis und Umstiegen. " +
        "Verspätung, Gleiswechsel und Ausfall stehen dabei, soweit Echtzeitdaten vorliegen (meist nur am Reisetag). Alle Zeiten sind Ortszeit. " +
        "Fahrpläne reichen einige Wochen bis Monate voraus. Abfragen sind begrenzt: lieber ein großes Zeitfenster als viele kleine Aufrufe, und bei Fehlern nicht sofort wiederholen.")]
    public async Task<Verbindungen> VerbindungenSuchenAsync(
        [Description("Startbahnhof: Name, z. B. Achern, oder Kennung aus bahnhof_suchen")] string von,
        [Description("Zielbahnhof: Name, z. B. Karlsruhe Hbf, oder Kennung aus bahnhof_suchen")] string nach,
        [Description("Reisetag als JJJJ-MM-TT, z. B. 2027-01-23. Ohne datum und abUhrzeit gilt jetzt.")] string? datum = null,
        [Description("Früheste Abfahrt als HH:MM, z. B. 10:00. Mit datum Pflicht; ohne datum gilt heute.")] string? abUhrzeit = null,
        [Description("Länge des Zeitfensters für die Abfahrt in Minuten, 30 bis 360")] int fensterMinuten = 120,
        [Description("Nur Verbindungen ohne Umstieg")] bool nurDirekt = false,
        CancellationToken cancellationToken = default)
    {
        // Meldungen in BahnException landen im Log des SDK: keine Bahnhöfe nennen (Bewegungsdaten).
        // Erst alles prüfen, dann fragen: Eine falsche Eingabe kostet keine Anfrage.
        if (fensterMinuten is < MinFenster or > MaxFenster)
        {
            throw new BahnException($"fensterMinuten muss zwischen {MinFenster} und {MaxFenster} liegen.");
        }

        var ab = Zeitpunkt(datum, abUhrzeit);
        var hinweise = new List<string>();
        var start = await BahnhofAsync(von, nameof(von), hinweise, cancellationToken);
        var ziel = await BahnhofAsync(nach, nameof(nach), hinweise, cancellationToken);
        if (start.Id == ziel.Id)
        {
            throw new BahnException("Start und Ziel sind derselbe Bahnhof.");
        }

        var plan = await transitous.VerbindungenAsync(start.Id, ziel.Id, ab, fensterMinuten, cancellationToken);
        var verbindungen = plan.Daten.Itineraries
            .Select(Verbindung)
            .Where(v => v.Zuege.Count > 0 && (!nurDirekt || v.Umstiege == 0))
            .OrderBy(v => v.Zuege[0].Abfahrt.Plan)
            .ThenBy(v => v.Zuege[^1].Ankunft.Plan)
            .ToArray();

        if (verbindungen.Length == 0)
        {
            hinweise.Add(nurDirekt && plan.Daten.Itineraries.Count > 0
                ? "Keine Direktverbindung im Zeitfenster, mit Umstieg gibt es welche."
                : "Keine Verbindung im Zeitfenster gefunden.");
        }
        else if (!verbindungen.Any(v => v.Zuege.Any(z => z.Echtzeit)))
        {
            hinweise.Add("Reine Planzeiten: Es liegen keine Echtzeitdaten vor. Zeiten und Gleise vor der Abfahrt noch einmal prüfen.");
        }

        return new Verbindungen(start, ziel, Lokal(ab), Lokal(time.GetUtcNow()), Lokal(plan.Stand), verbindungen, hinweise, Quelle);
    }

    [McpServerTool(Name = "bahnhof_suchen", ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("Sucht Bahnhöfe nach Namen und liefert ihre Kennungen. Nur nötig, wenn verbindungen_suchen den falschen Bahnhof gewählt hat; sonst direkt den Namen übergeben.")]
    public async Task<IReadOnlyList<Bahnhof>> BahnhofSuchenAsync(
        [Description("Name oder Teil des Namens, z. B. Karlsruhe")] string name,
        CancellationToken cancellationToken = default)
        => await SuchenAsync(name, nameof(name), cancellationToken);

    private async Task<Bahnhof> BahnhofAsync(string eingabe, string parameter, List<string> hinweise, CancellationToken cancellationToken)
    {
        if (KennungRegex().IsMatch(eingabe))
        {
            return new Bahnhof(eingabe, eingabe, null);
        }

        var treffer = await SuchenAsync(eingabe, parameter, cancellationToken);
        if (treffer.Count == 0)
        {
            throw new BahnException($"{parameter}: Kein Bahnhof mit diesem Namen gefunden.");
        }

        if (treffer.Count > 1)
        {
            hinweise.Add($"„{eingabe}“ wurde als „{treffer[0].Name}“ verstanden. Weitere Treffer: {string.Join("; ", treffer.Skip(1).Take(4).Select(b => $"{b.Name} [{b.Id}]"))}.");
        }

        return treffer[0];
    }

    private async Task<IReadOnlyList<Bahnhof>> SuchenAsync(string text, string parameter, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Length is < 2 or > 100)
        {
            throw new BahnException($"{parameter}: Name eines Bahnhofs mit 2 bis 100 Zeichen erwartet.");
        }

        var treffer = await transitous.BahnhoefeAsync(text, cancellationToken);
        return [.. treffer.Daten
            .DistinctBy(t => t.Id)
            .Select(t => new Bahnhof(t.Id, t.Name, t.Areas?.FirstOrDefault(g => g.Default)?.Name ?? t.Country))];
    }

    private DateTimeOffset Zeitpunkt(string? datum, string? abUhrzeit)
    {
        var jetzt = TimeZoneInfo.ConvertTime(time.GetUtcNow(), zone);
        if (datum is null && abUhrzeit is null)
        {
            return jetzt;
        }

        if (abUhrzeit is null)
        {
            throw new BahnException("Mit datum ist auch abUhrzeit nötig, z. B. 10:00.");
        }

        var heute = DateOnly.FromDateTime(jetzt.DateTime);
        var tag = heute;
        if (datum is not null && !DateOnly.TryParseExact(datum, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out tag))
        {
            throw new BahnException($"datum: gültiger Tag als JJJJ-MM-TT erwartet. Heute ist {heute:yyyy-MM-dd}.");
        }

        if (!TimeOnly.TryParseExact(abUhrzeit, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var uhrzeit))
        {
            throw new BahnException("abUhrzeit: Uhrzeit als HH:MM erwartet, z. B. 09:30.");
        }

        if (tag < heute)
        {
            throw new BahnException($"Der {tag:yyyy-MM-dd} liegt in der Vergangenheit. Heute ist {heute:yyyy-MM-dd}.");
        }

        var ortszeit = tag.ToDateTime(uhrzeit);
        if (zone.IsInvalidTime(ortszeit))
        {
            throw new BahnException("Diese Uhrzeit gibt es an dem Tag wegen der Zeitumstellung nicht.");
        }

        return new DateTimeOffset(ortszeit, zone.GetUtcOffset(ortszeit));
    }

    private Verbindung Verbindung(Reise reise)
    {
        // Fußwege am Umsteigebahnhof sind keine Züge.
        var zuege = reise.Legs.Where(l => l.Mode != "WALK").ToArray();
        var anschluesse = zuege.Zip(zuege.Skip(1));
        return new Verbindung(
            DauerMinuten: (int)(reise.EndTime - reise.StartTime).TotalMinutes,
            Umstiege: Math.Max(0, zuege.Length - 1),
            Fahrbar: !zuege.Any(Ausgefallen) && anschluesse.All(a => a.First.EndTime <= a.Second.StartTime),
            Zuege: [.. zuege.Select(Zug)]);
    }

    private Zug Zug(Teilstrecke zug) => new(
        Name: zug.DisplayName ?? zug.RouteShortName ?? "Zug",
        Richtung: zug.Headsign,
        Betreiber: zug.AgencyName,
        Abfahrt: Halt(zug.From, zug.ScheduledStartTime, zug.StartTime),
        Ankunft: Halt(zug.To, zug.ScheduledEndTime, zug.EndTime),
        Echtzeit: zug.RealTime,
        FaelltAus: Ausgefallen(zug));

    private Halt Halt(Ort ort, DateTimeOffset plan, DateTimeOffset aktuell) => new(
        Bahnhof: ort.Name,
        Plan: Lokal(plan),
        Aktuell: Lokal(aktuell),
        VerspaetungMinuten: (int)Math.Round((aktuell - plan).TotalMinutes),
        Gleis: ort.Track ?? ort.ScheduledTrack,
        PlanGleis: ort.ScheduledTrack);

    private static bool Ausgefallen(Teilstrecke zug) => zug.Cancelled || zug.From.Cancelled || zug.To.Cancelled;

    private DateTimeOffset Lokal(DateTimeOffset zeit) => TimeZoneInfo.ConvertTime(zeit, zone);

    // Kennungen von Transitous, z. B. de-DELFI_de:08317:33013: Quelle, Unterstrich, Kennung, ohne Leerzeichen.
    [GeneratedRegex(@"\A[A-Za-z]{2}-[^\s_]+_\S{1,150}\z")]
    private static partial Regex KennungRegex();
}

/// <param name="Von">Startbahnhof, wie er verstanden wurde.</param>
/// <param name="Nach">Zielbahnhof, wie er verstanden wurde.</param>
/// <param name="Ab">Früheste Abfahrt.</param>
/// <param name="Jetzt">Zeitpunkt dieser Antwort, damit das Modell das heutige Datum kennt.</param>
/// <param name="Stand">Zeitpunkt des Abrufs; kann wegen des Zwischenspeichers älter sein.</param>
public sealed record Verbindungen(
    Bahnhof Von,
    Bahnhof Nach,
    DateTimeOffset Ab,
    DateTimeOffset Jetzt,
    DateTimeOffset Stand,
    IReadOnlyList<Verbindung> Treffer,
    IReadOnlyList<string> Hinweise,
    string Quelle);

/// <param name="Id">Kennung für verbindungen_suchen.</param>
public sealed record Bahnhof(string Id, string Name, string? Ort);

/// <param name="Fahrbar">false, wenn ein Zug ausfällt oder ein Anschluss nach Echtzeit nicht mehr klappt.</param>
public sealed record Verbindung(int DauerMinuten, int Umstiege, bool Fahrbar, IReadOnlyList<Zug> Zuege);

/// <param name="Echtzeit">false: reine Planzeiten, eine Verspätung von 0 sagt dann nichts aus.</param>
public sealed record Zug(string Name, string? Richtung, string? Betreiber, Halt Abfahrt, Halt Ankunft, bool Echtzeit, bool FaelltAus);

/// <param name="Gleis">Aktuelles Gleis, ohne Echtzeit das geplante. null: unbekannt.</param>
public sealed record Halt(string Bahnhof, DateTimeOffset Plan, DateTimeOffset Aktuell, int VerspaetungMinuten, string? Gleis, string? PlanGleis);
