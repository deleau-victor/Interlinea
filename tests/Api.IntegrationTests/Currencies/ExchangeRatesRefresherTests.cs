using Api.Currencies;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Api.IntegrationTests.Currencies;

public sealed class ExchangeRatesRefresherTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>Waits, a few seconds at most, for <paramref name="done"/>.</summary>
    private static async Task<bool> EventuallyAsync(Func<bool> done)
    {
        for (int attempt = 0; attempt < 100 && !done(); attempt++)
            await Task.Delay(TimeSpan.FromMilliseconds(50), Cancellation);
        return done();
    }

    [Fact]
    public async Task TheRefresher_ChecksAgainAndAgain_NotOnlyAtTheStart()
    {
        // Arrange — rates stale as soon as fetched, checked every 20 ms of real time.
        var server = new RatesServer().AnswersAlways(RatesServer.Rates("2026-11-30", 1.1m));
        var options = new ExchangeRatesOptions { MaxAge = TimeSpan.FromTicks(1), CheckEvery = TimeSpan.FromMilliseconds(20) };
        options.Sources.Add(new Uri("https://primary.test/eur.json"));
        var source = new ExchangeRatesSource(new RatesClients(server), TimeProvider.System, Options.Create(options), new RecordingLogger<ExchangeRatesSource>());
        using var refresher = new ExchangeRatesRefresher(source, TimeProvider.System, Options.Create(options));

        // Act
        await refresher.StartAsync(Cancellation);
        bool fetchedThrice = await EventuallyAsync(() => server.Asked.Count >= 3);
        await refresher.StopAsync(Cancellation);

        // Assert
        fetchedThrice.Should().BeTrue();
    }

    [Fact]
    public async Task TheApi_FetchesTheRatesAsItStarts()
    {
        // Arrange — the test Api's rates server answers the sample, and nothing reaches the network.
        ApiFactory api = await ApiFactory.GetAsync();
        ExchangeRatesSource source = api.Services.GetRequiredService<ExchangeRatesSource>();

        // Act
        bool fetched = await EventuallyAsync(() => source.FetchedAt is not null);

        // Assert — 100 euros in soles, at the sample's 3.8047725.
        fetched.Should().BeTrue();
        source.PublishedOn.Should().Be(new DateOnly(2026, 11, 30));
        source.Current.Convert(new Money(100m, EUR), new CurrencyCode("PEN")).Should().Be(new Money(380.48m, new CurrencyCode("PEN")));
    }
}
