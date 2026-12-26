using System.Net;
using Api.Bahn;
using Api.Mcp;

namespace Api.Tests.Bahn;

public sealed class FahrplanToolsTests : IDisposable
{
    private readonly Testumgebung umgebung = new();
    private readonly CancellationToken cancellationToken = TestContext.Current.CancellationToken;

    public void Dispose() => umgebung.Dispose();

    [Fact]
    public async Task AchernKarlsruhe_Am23JanuarAb10Uhr()
    {
        var ergebnis = await Suchen(datum: "2027-01-23", abUhrzeit: "10:00");

        var erste = ergebnis.Treffer[0];
        var zug = Assert.Single(erste.Zuege);
        Assert.Equal(("RE2 (4712)", "3", "4"), (zug.Name, zug.Abfahrt.Gleis, zug.Ankunft.Gleis));
        // Ortszeit mit Versatz, nicht UTC.
        Assert.Equal("2027-01-23T10:17:00+01:00", zug.Abfahrt.Plan.ToString("yyyy-MM-ddTHH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture));
        Assert.False(zug.Echtzeit);
        Assert.Contains(ergebnis.Hinweise, h => h.StartsWith("Reine Planzeiten", StringComparison.Ordinal));
        Assert.Contains(ergebnis.Hinweise, h => h.Contains("„Karlsruhe“ wurde als „Karlsruhe Hbf“ verstanden", StringComparison.Ordinal));

        var plan = umgebung.Anfragen.Single(a => a.RequestUri!.AbsolutePath == "/api/v6/plan").RequestUri!.Query;
        Assert.Contains("time=2027-01-23T09%3A00%3A00Z", plan, StringComparison.Ordinal);
        Assert.Contains("searchWindow=7200", plan, StringComparison.Ordinal);
        Assert.Contains("realtimeMode=REALTIME_ANNOTATION_ONLY", plan, StringComparison.Ordinal);
        Assert.Equal(3, umgebung.Anfragen.Count);
    }

    [Fact]
    public async Task Sommerzeit_WirdUmgerechnet()
    {
        await Suchen(datum: "2027-07-01", abUhrzeit: "10:00");

        Assert.Contains("time=2027-07-01T08%3A00%3A00Z", umgebung.Anfragen[^1].RequestUri!.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Echtzeit_ZeigtGleiswechsel()
    {
        umgebung.PlanDatei = "plan-heute.json";

        var ergebnis = await Suchen();

        var zug = ergebnis.Treffer.Select(v => v.Zuege[0]).Single(z => z.Name == "RE2 (4716)");
        Assert.True(zug.Echtzeit);
        Assert.Equal(("3", "2"), (zug.Abfahrt.PlanGleis, zug.Abfahrt.Gleis));
        Assert.DoesNotContain(ergebnis.Hinweise, h => h.StartsWith("Reine Planzeiten", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NurDirekt_LaesstUmstiegeWegUndNutztDenCache()
    {
        var alle = await Suchen(datum: "2027-01-23", abUhrzeit: "10:00");
        var direkt = await Suchen(datum: "2027-01-23", abUhrzeit: "10:00", nurDirekt: true);

        Assert.Contains(alle.Treffer, v => v.Umstiege == 1 && v.Zuege.Count == 2);
        Assert.NotEmpty(direkt.Treffer);
        Assert.All(direkt.Treffer, v => Assert.Equal(0, v.Umstiege));
        Assert.Equal(3, umgebung.Anfragen.Count);
    }

    [Fact]
    public async Task VerspaetungAusfallUndVerpassterAnschluss_SindSichtbar()
    {
        // Nachgebaut: 1. Zug fällt aus; 2. Reise mit 15 Minuten Verspätung und 5 Minuten Umstieg.
        umgebung.Antwort = () => Testumgebung.Json(HttpStatusCode.OK, $$"""
            { "itineraries": [
              { "startTime": "2026-12-26T11:00:00Z", "endTime": "2026-12-26T11:30:00Z", "legs": [ {{Zug("RE1", "11:00", "11:00", "11:30", "11:30", ausfall: true)}} ] },
              { "startTime": "2026-12-26T11:10:00Z", "endTime": "2026-12-26T12:00:00Z", "legs": [
                {{Zug("RE2", "11:10", "11:20", "11:30", "11:45")}}, {{Zug("ICE3", "11:35", "11:35", "12:00", "12:00")}} ] } ] }
            """);

        var ergebnis = await umgebung.Vorspulen(umgebung.Tools.VerbindungenSuchenAsync("de-DELFI_a:1", "de-DELFI_b:2", cancellationToken: cancellationToken));

        Assert.True(ergebnis.Treffer[0].Zuege[0].FaelltAus);
        Assert.False(ergebnis.Treffer[0].Fahrbar);
        Assert.Equal((10, 15), (ergebnis.Treffer[1].Zuege[0].Abfahrt.VerspaetungMinuten, ergebnis.Treffer[1].Zuege[0].Ankunft.VerspaetungMinuten));
        Assert.False(ergebnis.Treffer[1].Fahrbar);
        Assert.Single(umgebung.Anfragen);
    }

    [Fact]
    public async Task AusserhalbDesFahrplans_NenntDenZeitraumOhnePause()
    {
        umgebung.Antwort = () => Testumgebung.Json(HttpStatusCode.BadRequest, """{"error":"query time 2028-06-01 09:00 is outside of loaded timetable window [2026-11-24 00:00, 2027-03-15 00:00["}""");

        var fehler = await Assert.ThrowsAsync<BahnException>(() => umgebung.Tools.VerbindungenSuchenAsync("de-DELFI_a:1", "de-DELFI_b:2", "2028-06-01", "10:00", cancellationToken: cancellationToken));

        Assert.Contains("ab 2026-11-24 bis vor 2027-03-15", fehler.Message, StringComparison.Ordinal);
        umgebung.Antwort = null;
        umgebung.Uhr.Advance(BahnDrossel.Abstand);
        await umgebung.Client.BahnhoefeAsync("Achern", cancellationToken);
    }

    [Theory]
    [InlineData("2027-01-23", null, 120)]
    [InlineData("23.1.", "10:00", 120)]
    [InlineData("2027-02-30", "10:00", 120)]
    [InlineData("2026-12-25", "10:00", 120)]
    [InlineData("2027-01-23", "25:00", 120)]
    [InlineData("2027-03-28", "02:30", 120)]
    [InlineData("2027-01-23", "10:00", 29)]
    [InlineData("2027-01-23", "10:00", 361)]
    public async Task UngueltigeEingaben_KostenKeineAnfrage(string datum, string? abUhrzeit, int fenster)
    {
        await Assert.ThrowsAsync<BahnException>(() => umgebung.Tools.VerbindungenSuchenAsync("Achern", "Karlsruhe", datum, abUhrzeit, fenster, cancellationToken: cancellationToken));

        Assert.Empty(umgebung.Anfragen);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" x ")]
    public async Task ZuKurzerBahnhofsname_KostetKeineAnfrage(string name)
    {
        await Assert.ThrowsAsync<BahnException>(() => umgebung.Tools.BahnhofSuchenAsync(name, cancellationToken));

        Assert.Empty(umgebung.Anfragen);
    }

    [Fact]
    public async Task UnbekannterBahnhof_IstEinFehler()
    {
        umgebung.Antwort = () => Testumgebung.Json(HttpStatusCode.OK, "[]");

        var fehler = await Assert.ThrowsAsync<BahnException>(() => umgebung.Tools.VerbindungenSuchenAsync("Entenhausen", "Karlsruhe", cancellationToken: cancellationToken));

        // Der Text landet im Log: Parameter nennen, nicht den Bahnhof.
        Assert.StartsWith("von:", fehler.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Entenhausen", fehler.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BahnhofSuchen_LiefertJedeKennungEinmal()
    {
        var bahnhoefe = await umgebung.Tools.BahnhofSuchenAsync("Achern", cancellationToken);

        Assert.Equal(new Bahnhof("de-DELFI_de:08317:33013", "Achern", "Achern"), bahnhoefe[0]);
        Assert.Equal(bahnhoefe.Count, bahnhoefe.DistinctBy(b => b.Id).Count());
    }

    private Task<Verbindungen> Suchen(string? datum = null, string? abUhrzeit = null, bool nurDirekt = false) =>
        umgebung.Vorspulen(umgebung.Tools.VerbindungenSuchenAsync("Achern", "Karlsruhe", datum, abUhrzeit, nurDirekt: nurDirekt, cancellationToken: cancellationToken));

    private static string Zug(string name, string abPlan, string ab, string anPlan, string an, bool ausfall = false) => $$"""
        { "mode": "REGIONAL_RAIL", "displayName": "{{name}}", "realTime": true, "cancelled": {{(ausfall ? "true" : "false")}},
          "scheduledStartTime": "2026-12-26T{{abPlan}}:00Z", "startTime": "2026-12-26T{{ab}}:00Z",
          "scheduledEndTime": "2026-12-26T{{anPlan}}:00Z", "endTime": "2026-12-26T{{an}}:00Z",
          "from": { "name": "A" }, "to": { "name": "B" } }
        """;
}
