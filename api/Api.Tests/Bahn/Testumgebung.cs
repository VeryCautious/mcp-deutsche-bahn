using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using Api.Bahn;
using Api.Mcp;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Api.Tests.Bahn;

/// <summary>Werkzeuge mit gestellter Uhr und Antworten von Transitous vom 26.12.2026, ohne Netz.</summary>
[SuppressMessage("ApiDesign", "RS0030", Justification = "Test mit Fake-Handler, ohne Sockets")]
internal sealed class Testumgebung : HttpMessageHandler, IHttpClientFactory
{
    public const string Kontakt = "https://example.org/kontakt";

    public Testumgebung(string kontakt = Kontakt)
    {
        Drossel = new BahnDrossel(Uhr);
        var options = Options.Create(new BahnOptions { Kontakt = kontakt, Zeitzone = "Europe/Berlin" });
        Client = new TransitousClient(this, Drossel, new BahnCache(Uhr), Uhr, options, NullLogger<TransitousClient>.Instance);
        Tools = new FahrplanTools(Client, Uhr, options);
    }

    public FakeTimeProvider Uhr { get; } = new(new DateTimeOffset(2026, 12, 26, 10, 40, 0, TimeSpan.Zero));

    public BahnDrossel Drossel { get; }

    public TransitousClient Client { get; }

    public FahrplanTools Tools { get; }

    public List<HttpRequestMessage> Anfragen { get; } = [];

    public string PlanDatei { get; set; } = "plan-vorschau.json";

    /// <summary>Ersetzt die Antwort, etwa für Fehler.</summary>
    public Func<HttpResponseMessage>? Antwort { get; set; }

    public HttpClient CreateClient(string name) => new(this, disposeHandler: false) { BaseAddress = new Uri("https://transitous.test/") };

    /// <summary>Spult die Uhr vor, bis die Aufgabe fertig ist; so vergeht der Abstand der Drossel ohne Warten.</summary>
    public async Task<T> Vorspulen<T>(Task<T> aufgabe)
    {
        for (var i = 0; i < 200 && !aufgabe.IsCompleted; i++)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
            Uhr.Advance(TimeSpan.FromMilliseconds(500));
        }

        return await aufgabe.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Anfragen.Add(request);
        if (Antwort is not null)
        {
            return Task.FromResult(Antwort());
        }

        var url = request.RequestUri!;
        var datei = url.AbsolutePath == "/api/v6/plan" ? PlanDatei
            : url.Query.Contains("achern", StringComparison.Ordinal) ? "bahnhof-achern.json" : "bahnhof-karlsruhe.json";
        return Task.FromResult(Json(HttpStatusCode.OK, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Bahn", "Antworten", datei))));
    }

    public static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };
}
