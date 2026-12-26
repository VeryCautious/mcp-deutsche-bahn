using System.Net;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Bahn;

public static class BahnRegistration
{
    public static IServiceCollection AddBahn(this IServiceCollection services)
    {
        services.AddOptions<BahnOptions>()
            .BindConfiguration(BahnOptions.Section)
            .Validate(o => BahnOptions.IstKontaktGueltig(o.Kontakt), "Bahn:Kontakt: E-Mail-Adresse oder https-Adresse erwartet.")
            .Validate(o => TimeZoneInfo.TryFindSystemTimeZoneById(o.Zeitzone, out _), "Bahn:Zeitzone: unbekannte Zeitzone, erwartet wird z. B. Europe/Berlin.")
            .ValidateOnStart();

        // Singletons: Drossel und Cache gelten für alle Anfragen dieser Instanz.
        services.AddSingleton<BahnDrossel>();
        services.AddSingleton<BahnCache>();
        services.AddSingleton<TransitousClient>();
        services.AddHttpClient(TransitousClient.HttpClientName, http =>
        {
            http.BaseAddress = new Uri("https://api.transitous.org/");
            http.Timeout = TimeSpan.FromSeconds(20);
            http.MaxResponseContentBufferSize = 10 * 1024 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = false,
        });
        return services;
    }
}
