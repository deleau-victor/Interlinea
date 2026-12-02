using Domain.Reference.Airports;
using Domain.Reference.Carriers;

namespace Api.ReferenceData;

internal static class ReferenceDataServices
{
    /// <summary>
    /// One airport catalog and one index of carrier names for the whole Api, read from the files
    /// <c>ReferenceData:Airports</c> and <c>ReferenceData:Airlines</c> name, relative to the Api's
    /// own folder; the carrier aliases from <c>ReferenceData:CarrierAliases</c>.
    /// </summary>
    public static IServiceCollection AddReferenceData(this IServiceCollection services, IConfiguration configuration) =>
        services
            .AddSingleton(provider => AirportCatalogLoader.Load(
                PathOf(configuration, AirportCatalogLoader.ConfigurationKey),
                provider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AirportCatalogLoader))))
            .AddSingleton(provider => CarrierNamesLoader.Load(
                PathOf(configuration, CarrierNamesLoader.ConfigurationKey),
                configuration.GetSection(CarrierNamesLoader.AliasesKey).Get<Dictionary<string, string>>() ?? [],
                provider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(CarrierNamesLoader))));

    private static string PathOf(IConfiguration configuration, string key) =>
        Path.Combine(AppContext.BaseDirectory, configuration[key] ?? throw new InvalidOperationException($"{key} is not configured."));

    /// <summary>Loaded now: a missing file stops the start, not the first search to compose.</summary>
    public static WebApplication LoadReferenceData(this WebApplication app)
    {
        _ = app.Services.GetRequiredService<AirportCatalog>();
        _ = app.Services.GetRequiredService<CarrierNames>();
        return app;
    }
}
