using Api.Currencies;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Api.IntegrationTests.Currencies;

public sealed class ExchangeRatesSourceTests
{
    private static readonly Uri Primary = new("https://primary.test/eur.json");
    private static readonly Uri Fallback = new("https://fallback.test/eur.json");

    /// <summary>Monday 30 November 2026, noon UTC.</summary>
    private static readonly DateTimeOffset Monday = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static ExchangeRatesSource Source(RatesServer server, ManualClock clock, RecordingLogger<ExchangeRatesSource>? logger = null)
    {
        var options = new ExchangeRatesOptions { MaxAge = TimeSpan.FromHours(24), CheckEvery = TimeSpan.FromHours(1) };
        options.Sources.Add(Primary);
        options.Sources.Add(Fallback);
        return new ExchangeRatesSource(new RatesClients(server), clock, Options.Create(options), logger ?? new RecordingLogger<ExchangeRatesSource>());
    }

    private static Money InDollars(ExchangeRatesSource source) => source.Current.Convert(new Money(100m, EUR), USD);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Refresh_TheFirstTime_FetchesTheRates()
    {
        // Arrange
        var server = new RatesServer().Answers(RatesServer.Rates("2026-11-30", 1.1m));
        var clock = new ManualClock(Monday);
        ExchangeRatesSource source = Source(server, clock);

        // Act
        await source.RefreshIfStaleAsync(Cancellation);

        // Assert
        InDollars(source).Should().Be(new Money(110m, USD));
        source.FetchedAt.Should().Be(Monday);
        source.PublishedOn.Should().Be(new DateOnly(2026, 11, 30));
        server.Asked.Should().Equal(Primary);
    }

    [Fact]
    public async Task Refresh_WithinADay_DoesNotFetchAgain()
    {
        // Arrange
        var server = new RatesServer().Answers(RatesServer.Rates("2026-11-30", 1.1m)).Answers(RatesServer.Rates("2026-12-01", 1.2m));
        var clock = new ManualClock(Monday);
        ExchangeRatesSource source = Source(server, clock);
        await source.RefreshIfStaleAsync(Cancellation);
        clock.Advance(TimeSpan.FromHours(24) - TimeSpan.FromSeconds(1));

        // Act
        await source.RefreshIfStaleAsync(Cancellation);

        // Assert
        server.Asked.Should().HaveCount(1);
        InDollars(source).Should().Be(new Money(110m, USD));
    }

    [Fact]
    public async Task Refresh_ADayAfterTheFetch_FetchesAgain_AndUsesTheNewRates()
    {
        // Arrange
        var server = new RatesServer().Answers(RatesServer.Rates("2026-11-30", 1.1m)).Answers(RatesServer.Rates("2026-12-01", 1.2m));
        var clock = new ManualClock(Monday);
        ExchangeRatesSource source = Source(server, clock);
        await source.RefreshIfStaleAsync(Cancellation);
        clock.Advance(TimeSpan.FromHours(24));

        // Act
        await source.RefreshIfStaleAsync(Cancellation);

        // Assert
        server.Asked.Should().Equal(Primary, Primary);
        InDollars(source).Should().Be(new Money(120m, USD));
        source.FetchedAt.Should().Be(Monday.AddHours(24));
    }

    [Fact]
    public async Task Refresh_OnASaturday_RatesPublishedOnFriday_AreNotFetchedEveryHour()
    {
        // Arrange — no publication at the weekend: fetched on Saturday, the rates are dated Friday.
        var server = new RatesServer().Answers(RatesServer.Rates("2026-12-04", 1.1m)).Answers(RatesServer.Rates("2026-12-04", 1.1m));
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero));
        ExchangeRatesSource source = Source(server, clock);
        await source.RefreshIfStaleAsync(Cancellation);
        clock.Advance(TimeSpan.FromHours(1));

        // Act
        await source.RefreshIfStaleAsync(Cancellation);

        // Assert — the day counts from the fetch, not from the publication.
        server.Asked.Should().HaveCount(1);
    }

    [Fact]
    public async Task Refresh_WhenTheFirstAddressFails_TriesTheSecond()
    {
        // Arrange
        var server = new RatesServer().Fails().Answers(RatesServer.Rates("2026-11-30", 1.1m));
        ExchangeRatesSource source = Source(server, new ManualClock(Monday));

        // Act
        await source.RefreshIfStaleAsync(Cancellation);

        // Assert
        server.Asked.Should().Equal(Primary, Fallback);
        InDollars(source).Should().Be(new Money(110m, USD));
    }

    [Fact]
    public async Task Refresh_WhenTheFirstAddressAnswersNonsense_TriesTheSecond()
    {
        // Arrange — a 200 that carries an error page.
        var server = new RatesServer().Answers("<html>maintenance</html>").Answers(RatesServer.Rates("2026-11-30", 1.1m));
        ExchangeRatesSource source = Source(server, new ManualClock(Monday));

        // Act
        await source.RefreshIfStaleAsync(Cancellation);

        // Assert
        server.Asked.Should().Equal(Primary, Fallback);
        InDollars(source).Should().Be(new Money(110m, USD));
    }

    [Fact]
    public async Task Refresh_WhenEveryAddressFails_KeepsTheLastRates_AndWarns()
    {
        // Arrange — good rates yesterday, nothing today.
        var server = new RatesServer().Answers(RatesServer.Rates("2026-11-30", 1.1m)).Fails().Fails();
        var clock = new ManualClock(Monday);
        var logger = new RecordingLogger<ExchangeRatesSource>();
        ExchangeRatesSource source = Source(server, clock, logger);
        await source.RefreshIfStaleAsync(Cancellation);
        clock.Advance(TimeSpan.FromHours(25));

        // Act
        await source.RefreshIfStaleAsync(Cancellation);

        // Assert
        InDollars(source).Should().Be(new Money(110m, USD));
        source.FetchedAt.Should().Be(Monday);
        server.Asked.Should().Equal(Primary, Primary, Fallback);
        logger.Entries.Where(entry => entry.Level == LogLevel.Warning).Should().ContainSingle()
            .Which.Message.Should().Contain("2026-11-30");
    }

    [Fact]
    public async Task Refresh_AfterEveryAddressFailed_TriesAgainAtTheNextCheck()
    {
        // Arrange — stale and unreachable an hour ago, back now.
        var server = new RatesServer().Answers(RatesServer.Rates("2026-11-30", 1.1m)).Fails().Fails()
            .Answers(RatesServer.Rates("2026-12-01", 1.2m));
        var clock = new ManualClock(Monday);
        ExchangeRatesSource source = Source(server, clock);
        await source.RefreshIfStaleAsync(Cancellation);
        clock.Advance(TimeSpan.FromHours(25));
        await source.RefreshIfStaleAsync(Cancellation);
        clock.Advance(TimeSpan.FromHours(1));

        // Act
        await source.RefreshIfStaleAsync(Cancellation);

        // Assert
        InDollars(source).Should().Be(new Money(120m, USD));
    }

    [Fact]
    public async Task Current_BeforeAnyRateWasFetched_ConvertsNothingButTheEuroToItself()
    {
        // Arrange — the Api started while every address was down.
        var server = new RatesServer().Fails().Fails();
        ExchangeRatesSource source = Source(server, new ManualClock(Monday));
        await source.RefreshIfStaleAsync(Cancellation);

        // Act
        Func<Money> toDollars = () => InDollars(source);

        // Assert — a search in euros needs no rate; one in dollars cannot be priced.
        source.FetchedAt.Should().BeNull();
        source.Current.Convert(new Money(40m, EUR), EUR).Should().Be(new Money(40m, EUR));
        toDollars.Should().ThrowExactly<InvalidOperationException>();
    }
}
