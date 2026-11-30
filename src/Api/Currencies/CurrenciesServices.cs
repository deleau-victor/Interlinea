namespace Api.Currencies;

internal static class CurrenciesServices
{
    /// <summary>One source of exchange rates for the whole Api, kept fresh in the background.</summary>
    public static IServiceCollection AddExchangeRates(this IServiceCollection services)
    {
        services.AddOptions<ExchangeRatesOptions>()
            .BindConfiguration(ExchangeRatesOptions.Section)
            .Validate(rates => rates.IsValid, "ExchangeRates: at least one source, MaxAge > 0 and CheckEvery > 0 are required.")
            .ValidateOnStart();
        services.AddHttpClient(ExchangeRatesSource.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(30));
        services.AddSingleton<ExchangeRatesSource>();
        services.AddHostedService<ExchangeRatesRefresher>();
        return services;
    }
}
