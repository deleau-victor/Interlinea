using Microsoft.Extensions.Options;

namespace Api.Currencies;

/// <summary>
/// The exchange rates of the day, kept in memory and fetched again once they are a day old.
/// </summary>
/// <remarks>
/// The day counts from the fetch, not from the publication: nothing is published at the
/// weekend, and rates dated Friday, fetched on Saturday, would otherwise be fetched again at
/// every check. When no address answers, the last rates are kept, however old: a weight in
/// euros converted at yesterday's rate is still right to a fraction of a percent.
/// </remarks>
internal sealed partial class ExchangeRatesSource(
    IHttpClientFactory http, TimeProvider clock, IOptions<ExchangeRatesOptions> options, ILogger<ExchangeRatesSource> logger)
{
    public const string HttpClientName = "exchange-rates";

    private static readonly ExchangeRates NoRates = new([]);

    private sealed record Snapshot(ExchangeRates Rates, DateOnly PublishedOn, DateTimeOffset FetchedAt);

    /// <summary>Replaced whole, never changed: a reader sees the old rates or the new ones, not a mix.</summary>
    private volatile Snapshot? _current;

    /// <summary>The last rates fetched; before the first fetch, none, so that only the euro converts to itself.</summary>
    public ExchangeRates Current => _current?.Rates ?? NoRates;

    public DateTimeOffset? FetchedAt => _current?.FetchedAt;

    public DateOnly? PublishedOn => _current?.PublishedOn;

    /// <summary>Fetches the rates when there are none yet, or when they are a day old; tries each address in turn.</summary>
    public async Task RefreshIfStaleAsync(CancellationToken cancellation)
    {
        DateTimeOffset now = clock.GetUtcNow();
        if (_current is { } current && now - current.FetchedAt < options.Value.MaxAge)
            return;

        HttpClient client = http.CreateClient(HttpClientName);
        foreach (Uri address in options.Value.Sources)
        {
            try
            {
                EuroRates read = EuroRatesReader.Read(await client.GetStringAsync(address, cancellation));
                _current = new Snapshot(read.Rates, read.PublishedOn, now);
                LogFetched(logger, read.Count, read.PublishedOn, address);
                return;
            }
            catch (Exception failure) when (failure is HttpRequestException or InvalidDataException
                || (failure is TaskCanceledException && !cancellation.IsCancellationRequested))
            {
                LogAddressFailed(logger, address, failure.Message);
            }
        }

        LogKept(logger, _current?.PublishedOn.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "none");
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} exchange rates of {PublishedOn} fetched from {Address}")]
    private static partial void LogFetched(ILogger logger, int count, DateOnly publishedOn, Uri address);

    [LoggerMessage(Level = LogLevel.Information, Message = "No exchange rates from {Address}: {Reason}")]
    private static partial void LogAddressFailed(ILogger logger, Uri address, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No address answered: the exchange rates of {PublishedOn} are kept")]
    private static partial void LogKept(ILogger logger, string publishedOn);
}
