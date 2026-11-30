using Microsoft.Extensions.Options;

namespace Api.Currencies;

/// <summary>
/// Fetches the rates as the Api starts, then checks their age every <c>ExchangeRates:CheckEvery</c>:
/// a search never waits on the rates server.
/// </summary>
internal sealed class ExchangeRatesRefresher(ExchangeRatesSource source, TimeProvider clock, IOptions<ExchangeRatesOptions> options)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.CheckEvery, clock);
        do
            await source.RefreshIfStaleAsync(stoppingToken);
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
