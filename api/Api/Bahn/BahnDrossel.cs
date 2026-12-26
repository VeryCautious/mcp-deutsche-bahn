namespace Api.Bahn;

/// <summary>
/// Schützt Transitous vor uns. Jede ausgehende Anfrage braucht vorher einen Platz:
/// <list type="bullet">
/// <item>Vorrat von 20 Anfragen, alle 3 Minuten kommt eine dazu. Das sind auf Dauer höchstens 480 am
/// Tag; ab 720 möchten die Betreiber vorher gefragt werden.</item>
/// <item>Mindestens 2 Sekunden Abstand zwischen zwei Anfragen, auch bei parallelen Aufrufen.</item>
/// <item>Pause nach Fehlern: 1 Minute, dann doppelt so lang, höchstens 1 Stunde. Lehnt der Server uns
/// ab (429, 401, 403), mindestens 15 Minuten. Ein längeres Retry-After gilt immer.</item>
/// </list>
/// Wiederholt wird nirgends automatisch. Der Stand liegt im Speicher der Instanz, deshalb läuft die
/// Function mit maxInstances: 1 (project.yaml, geprüft in ProjektTests).
/// </summary>
public sealed class BahnDrossel(TimeProvider time)
{
    public const int Vorrat = 20;
    public static readonly TimeSpan Nachfuellen = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan Abstand = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan MaxWarten = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan PauseNachAblehnung = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan PauseNachFehler = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MaxPauseNachFehler = TimeSpan.FromHours(1);

    private readonly Lock sperre = new();
    private int verfuegbar = Vorrat;
    private DateTimeOffset aufgefuelltBis = time.GetUtcNow();
    private DateTimeOffset naechsterPlatz = DateTimeOffset.MinValue;
    private DateTimeOffset pauseBis = DateTimeOffset.MinValue;
    private int fehlerInFolge;

    /// <summary>Wartet auf den nächsten Platz oder lehnt sofort ab, wenn es zu lange dauern würde.</summary>
    public async Task BelegenAsync(CancellationToken cancellationToken)
    {
        TimeSpan warten;
        lock (sperre)
        {
            var jetzt = time.GetUtcNow();
            PausePruefen(jetzt);
            Auffuellen(jetzt);
            if (verfuegbar == 0)
            {
                throw new BahnException($"Das eigene Limit für Fahrplanabfragen ist erreicht. Nächste Abfrage in {Dauer(aufgefuelltBis + Nachfuellen - jetzt)}. Bitte nicht sofort erneut versuchen.");
            }

            var platz = naechsterPlatz > jetzt ? naechsterPlatz : jetzt;
            warten = platz - jetzt;
            if (warten > MaxWarten)
            {
                throw new BahnException("Gerade laufen zu viele Fahrplanabfragen gleichzeitig. Bitte die Abfragen nacheinander stellen.");
            }

            verfuegbar--;
            naechsterPlatz = platz + Abstand;
        }

        if (warten > TimeSpan.Zero)
        {
            await Task.Delay(warten, time, cancellationToken);
            lock (sperre)
            {
                // Inzwischen kann eine andere Anfrage gescheitert sein.
                PausePruefen(time.GetUtcNow());
            }
        }
    }

    public void Erfolg()
    {
        lock (sperre)
        {
            fehlerInFolge = 0;
        }
    }

    /// <summary>Meldet eine gescheiterte Anfrage und liefert die Pause, die daraus folgt.</summary>
    /// <param name="abgelehnt">Der Server will uns gerade nicht (429, 401, 403).</param>
    /// <param name="retryAfter">Wartezeit laut Server, falls genannt.</param>
    public TimeSpan Fehler(bool abgelehnt, TimeSpan? retryAfter = null)
    {
        lock (sperre)
        {
            var pause = PauseNachFehler * Math.Pow(2, Math.Min(fehlerInFolge, 10));
            fehlerInFolge++;
            pause = pause > MaxPauseNachFehler ? MaxPauseNachFehler : pause;
            if (abgelehnt && pause < PauseNachAblehnung)
            {
                pause = PauseNachAblehnung;
            }

            if (retryAfter > pause)
            {
                pause = retryAfter.Value;
            }

            var bis = time.GetUtcNow() + pause;
            pauseBis = bis > pauseBis ? bis : pauseBis;
            return pause;
        }
    }

    private void PausePruefen(DateTimeOffset jetzt)
    {
        if (pauseBis > jetzt)
        {
            throw new BahnException($"Der Fahrplandienst hat zuletzt Fehler gemeldet, deshalb pausieren die Abfragen. Weiter geht es in {Dauer(pauseBis - jetzt)}. Bitte erst danach erneut versuchen.");
        }
    }

    private void Auffuellen(DateTimeOffset jetzt)
    {
        var neu = (int)Math.Min((jetzt - aufgefuelltBis) / Nachfuellen, Vorrat);
        if (neu <= 0)
        {
            return;
        }

        verfuegbar = Math.Min(Vorrat, verfuegbar + neu);
        // Voll: Die Uhr beginnt neu, sonst sammelte sich über den Vorrat hinaus Guthaben an.
        aufgefuelltBis = verfuegbar == Vorrat ? jetzt : aufgefuelltBis + (neu * Nachfuellen);
    }

    private static string Dauer(TimeSpan dauer) => dauer < TimeSpan.FromMinutes(1)
        ? "weniger als einer Minute"
        : $"etwa {Math.Ceiling(dauer.TotalMinutes):0} Minuten";
}
