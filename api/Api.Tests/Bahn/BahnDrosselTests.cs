using Api.Bahn;
using Microsoft.Extensions.Time.Testing;

namespace Api.Tests.Bahn;

public sealed class BahnDrosselTests
{
    private readonly FakeTimeProvider uhr = new(DateTimeOffset.UnixEpoch.AddYears(50));
    private readonly CancellationToken cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public void Dauerlast_BleibtUnterDerSchwelleVonTransitous()
    {
        // Ab 720 Anfragen in 24 Stunden wollen die Betreiber vorher gefragt werden.
        var proTag = BahnDrossel.Vorrat + (TimeSpan.FromDays(1) / BahnDrossel.Nachfuellen);

        Assert.True(proTag <= 720 * 0.75, $"{proTag} Anfragen am Tag sind zu nah an 720.");
    }

    [Fact]
    public async Task EndlosschleifeUeberEinenTag_BleibtImLimit()
    {
        var drossel = new BahnDrossel(uhr);
        var erlaubt = 0;
        for (var i = 0; i < TimeSpan.FromDays(1) / BahnDrossel.Abstand; i++)
        {
            try
            {
                await drossel.BelegenAsync(cancellationToken);
                erlaubt++;
            }
            catch (BahnException)
            {
                // Erwartet, sobald der Vorrat leer ist.
            }

            uhr.Advance(BahnDrossel.Abstand);
        }

        Assert.InRange(erlaubt, 480, 500);
    }

    [Fact]
    public async Task ParalleleAnfragen_HaltenAbstandUndWerdenBegrenzt()
    {
        var drossel = new BahnDrossel(uhr);
        var plaetze = Enumerable.Range(0, 10).Select(_ => drossel.BelegenAsync(cancellationToken)).ToArray();

        // Sofort, dann nach 2, 4, 6, 8 und 10 Sekunden; der Rest müsste länger warten als erlaubt.
        Assert.Equal(1, plaetze.Count(p => p.IsCompletedSuccessfully));
        Assert.Equal(4, plaetze.Count(p => p.IsFaulted));
        uhr.Advance(BahnDrossel.Abstand);
        await plaetze[1].WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        Assert.False(plaetze[2].IsCompleted);
        uhr.Advance(BahnDrossel.MaxWarten);
        await Task.WhenAll(plaetze[..6]).WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        await Assert.ThrowsAsync<BahnException>(() => plaetze[9]);
    }

    [Fact]
    public async Task Fehler_VerlaengernDiePauseUndErfolgSetztZurueck()
    {
        var drossel = new BahnDrossel(uhr);

        Assert.Equal(TimeSpan.FromMinutes(1), drossel.Fehler(abgelehnt: false));
        Assert.Equal(TimeSpan.FromMinutes(2), drossel.Fehler(abgelehnt: false));
        await Assert.ThrowsAsync<BahnException>(() => drossel.BelegenAsync(cancellationToken));
        uhr.Advance(TimeSpan.FromMinutes(2));
        await drossel.BelegenAsync(cancellationToken);
        drossel.Erfolg();
        Assert.Equal(TimeSpan.FromMinutes(1), drossel.Fehler(abgelehnt: false));
        for (var i = 0; i < 20; i++)
        {
            drossel.Fehler(abgelehnt: false);
        }

        Assert.Equal(TimeSpan.FromHours(1), drossel.Fehler(abgelehnt: false));
    }

    [Fact]
    public void Ablehnung_PausiertLangeUndBeachtetRetryAfter()
    {
        Assert.Equal(BahnDrossel.PauseNachAblehnung, new BahnDrossel(uhr).Fehler(abgelehnt: true, TimeSpan.FromSeconds(1)));
        Assert.Equal(TimeSpan.FromHours(3), new BahnDrossel(uhr).Fehler(abgelehnt: true, TimeSpan.FromHours(3)));
    }

    [Fact]
    public async Task WartendeAnfrage_GehtNachEinemFehlerNichtMehrHinaus()
    {
        var drossel = new BahnDrossel(uhr);
        await drossel.BelegenAsync(cancellationToken);
        var wartet = drossel.BelegenAsync(cancellationToken);
        drossel.Fehler(abgelehnt: true);
        uhr.Advance(BahnDrossel.Abstand);

        await Assert.ThrowsAsync<BahnException>(() => wartet);
    }
}
