namespace Api.Bahn;

/// <summary>
/// Antworten im Speicher. Gleiche Fragen, auch gleichzeitige, lösen nur eine Anfrage aus. Fehler
/// bleiben nicht liegen; vor einem neuen Versuch schützt die Pause der <see cref="BahnDrossel"/>.
/// </summary>
public sealed class BahnCache(TimeProvider time)
{
    public const int MaxEintraege = 300;

    private readonly Lock sperre = new();
    private readonly Dictionary<string, Eintrag> eintraege = new(StringComparer.Ordinal);

    public async Task<T> HolenAsync<T>(string schluessel, TimeSpan dauer, Func<Task<T>> laden, CancellationToken cancellationToken)
    {
        Task<T> aufgabe;
        lock (sperre)
        {
            var jetzt = time.GetUtcNow();
            if (eintraege.TryGetValue(schluessel, out var vorhanden) && vorhanden.IstBrauchbar(jetzt))
            {
                aufgabe = (Task<T>)vorhanden.Aufgabe;
            }
            else
            {
                Aufraeumen(jetzt);
                aufgabe = laden();
                eintraege[schluessel] = new Eintrag(aufgabe, jetzt + dauer);
            }
        }

        // Bricht eine Person ab, läuft die gemeinsame Anfrage für die anderen weiter.
        return await aufgabe.WaitAsync(cancellationToken);
    }

    private void Aufraeumen(DateTimeOffset jetzt)
    {
        if (eintraege.Count < MaxEintraege)
        {
            return;
        }

        foreach (var alt in eintraege.Where(e => !e.Value.IstBrauchbar(jetzt)).Select(e => e.Key).ToArray())
        {
            eintraege.Remove(alt);
        }

        while (eintraege.Count >= MaxEintraege)
        {
            eintraege.Remove(eintraege.MinBy(e => e.Value.GueltigBis).Key);
        }
    }

    private sealed record Eintrag(Task Aufgabe, DateTimeOffset GueltigBis)
    {
        public bool IstBrauchbar(DateTimeOffset jetzt) => !Aufgabe.IsCompleted || (Aufgabe.IsCompletedSuccessfully && GueltigBis > jetzt);
    }
}
