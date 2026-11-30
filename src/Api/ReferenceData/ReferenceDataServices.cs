using Domain.Reference.Airports;

namespace Api.ReferenceData;

internal static class ReferenceDataServices
{
    /// <summary>
    /// One airport catalog for the whole Api, read from the file <c>ReferenceData:Airports</c>
    /// names, relative to the Api's own folder.
    /// </summary>
    public static IServiceCollection AddReferenceData(this IServiceCollection services, IConfiguration configuration) =>
        services.AddSingleton(provider => AirportCatalogLoader.Load(
            Path.Combine(AppContext.BaseDirectory, configuration[AirportCatalogLoader.ConfigurationKey]
                ?? throw new InvalidOperationException($"{AirportCatalogLoader.ConfigurationKey} is not configured.")),
            provider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AirportCatalogLoader))));

    /// <summary>Loaded now: a missing file stops the start, not the first search to compose.</summary>
    public static WebApplication LoadReferenceData(this WebApplication app)
    {
        _ = app.Services.GetRequiredService<AirportCatalog>();
        return app;
    }
}
