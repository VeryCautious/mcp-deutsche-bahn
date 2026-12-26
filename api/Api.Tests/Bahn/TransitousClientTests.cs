using System.Net;
using System.Net.Http.Headers;
using Api.Bahn;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Api.Tests.Bahn;

public sealed class TransitousClientTests
{
    private readonly CancellationToken cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task GleicheFragen_LoesenNurEineAnfrageAus()
    {
        using var umgebung = new Testumgebung();

        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => umgebung.Client.BahnhoefeAsync("Achern", cancellationToken)));
        await umgebung.Client.BahnhoefeAsync(" ACHERN ", cancellationToken);
        Assert.Single(umgebung.Anfragen);

        umgebung.Uhr.Advance(TransitousClient.CacheBahnhoefe);
        await umgebung.Client.BahnhoefeAsync("Achern", cancellationToken);
        Assert.Equal(2, umgebung.Anfragen.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.Found)]
    public async Task Fehlerstatus_WirdNichtWiederholtUndStopptWeitereAnfragen(HttpStatusCode status)
    {
        using var umgebung = new Testumgebung { Antwort = () => new HttpResponseMessage(status) };

        await Assert.ThrowsAsync<BahnException>(() => umgebung.Client.BahnhoefeAsync("Achern", cancellationToken));
        await Assert.ThrowsAsync<BahnException>(() => umgebung.Client.BahnhoefeAsync("Achern", cancellationToken));
        await Assert.ThrowsAsync<BahnException>(() => umgebung.Client.BahnhoefeAsync("Karlsruhe", cancellationToken));
        Assert.Single(umgebung.Anfragen);

        // Erholung: nach der Pause geht es weiter.
        umgebung.Antwort = null;
        umgebung.Uhr.Advance(BahnDrossel.PauseNachAblehnung);
        Assert.NotEmpty((await umgebung.Client.BahnhoefeAsync("Achern", cancellationToken)).Daten);
    }

    [Fact]
    public async Task RetryAfter_WirdBeachtet()
    {
        using var umgebung = new Testumgebung
        {
            Antwort = () => new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromHours(2)) } },
        };
        await Assert.ThrowsAsync<BahnException>(() => umgebung.Client.BahnhoefeAsync("Achern", cancellationToken));
        umgebung.Antwort = null;

        umgebung.Uhr.Advance(TimeSpan.FromMinutes(119));
        await Assert.ThrowsAsync<BahnException>(() => umgebung.Client.BahnhoefeAsync("Achern", cancellationToken));
        umgebung.Uhr.Advance(TimeSpan.FromMinutes(1));
        await umgebung.Client.BahnhoefeAsync("Achern", cancellationToken);
    }

    [Fact]
    public async Task TimeoutNetzfehlerUndKaputteAntwort_PausierenMitVerstaendlicherMeldung()
    {
        Func<HttpResponseMessage>[] faelle =
        [
            () => throw new TaskCanceledException("Timeout"),
            () => throw new HttpRequestException("Verbindung abgebrochen"),
            () => Testumgebung.Json(HttpStatusCode.OK, "<html>"),
            () => Testumgebung.Json(HttpStatusCode.OK, "null"),
        ];
        foreach (var fall in faelle)
        {
            using var umgebung = new Testumgebung { Antwort = fall };
            var fehler = await Assert.ThrowsAsync<BahnException>(() => umgebung.Client.BahnhoefeAsync("Achern", cancellationToken));
            Assert.Contains("antwortet gerade nicht", fehler.Message, StringComparison.Ordinal);
            await Assert.ThrowsAsync<BahnException>(() => umgebung.Client.BahnhoefeAsync("Achern", cancellationToken));
            Assert.Single(umgebung.Anfragen);
        }
    }

    [Fact]
    public async Task OhneKontakt_GehtNichtsHinaus()
    {
        using var umgebung = new Testumgebung(kontakt: "");

        await Assert.ThrowsAsync<BahnException>(() => umgebung.Client.BahnhoefeAsync("Achern", cancellationToken));
        Assert.Empty(umgebung.Anfragen);
    }

    [Fact]
    public async Task UserAgent_NenntNameVersionUndKontakt()
    {
        using var umgebung = new Testumgebung();
        await umgebung.Client.BahnhoefeAsync("Achern", cancellationToken);

        Assert.Matches(@"^mcp-deutsche-bahn/[\d.]+ \(https://example\.org/kontakt\)$", umgebung.Anfragen[0].Headers.UserAgent.ToString());
    }

    [Theory]
    [InlineData("", "Europe/Berlin", true)]
    [InlineData("ich@example.org", "Europe/Berlin", true)]
    [InlineData("https://example.org/bahn", "Europe/Berlin", true)]
    [InlineData("ich", "Europe/Berlin", false)]
    [InlineData("ich@example.org\r\nX: 1", "Europe/Berlin", false)]
    [InlineData("", "Europe/Achern", false)]
    [InlineData("", "", false)]
    public void Konfiguration_WirdGeprueft(string kontakt, string zeitzone, bool gueltig)
    {
        var werte = new Dictionary<string, string?> { ["Bahn:Kontakt"] = kontakt, ["Bahn:Zeitzone"] = zeitzone };
        using var provider = new ServiceCollection()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(werte).Build())
            .AddSingleton(TimeProvider.System)
            .AddLogging()
            .AddBahn()
            .BuildServiceProvider();

        var fehler = Record.Exception(() => provider.GetRequiredService<IOptions<BahnOptions>>().Value);

        Assert.Equal(gueltig, fehler is null);
        if (gueltig)
        {
            Assert.NotNull(provider.GetRequiredService<TransitousClient>());
        }
    }
}
