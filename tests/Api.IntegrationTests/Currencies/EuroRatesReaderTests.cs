using Api.Currencies;

namespace Api.IntegrationTests.Currencies;

/// <summary>Against <c>eur.sample.json</c>: the exchange-api file of 2026-11-30, whole.</summary>
public sealed class EuroRatesReaderTests
{
    private static string Sample() => RatesServer.Sample();

    private static readonly CurrencyCode PEN = new("PEN");

    [Fact]
    public void Read_TheRealFile_ConvertsFromTheEuro_AndBack()
    {
        // Act
        EuroRates read = EuroRatesReader.Read(Sample());

        // Assert — 1.09164074 dollars and 3.8047725 soles for one euro.
        read.PublishedOn.Should().Be(new DateOnly(2026, 11, 30));
        read.Rates.Convert(new Money(100m, EUR), USD).Should().Be(new Money(109.16m, USD));
        read.Rates.Convert(new Money(100m, EUR), PEN).Should().Be(new Money(380.48m, PEN));
        read.Rates.Convert(new Money(109.16m, USD), EUR).Should().Be(new Money(100m, EUR));
    }

    [Fact]
    public void Read_TheRealFile_KeepsTheThreeLetterCodes_ButTheEuroItself()
    {
        // Act — 339 entries: 288 three-letter codes, euro included, and 51 longer token names.
        EuroRates read = EuroRatesReader.Read(Sample());

        // Assert
        read.Count.Should().Be(287);
    }

    [Fact]
    public void Read_LeavesOutWhatIsNotARate()
    {
        // Arrange — a token name, a zero, a negative, a string, beside two good rates.
        string json = """{ "date": "2026-11-30", "eur": { "usd": 1.1, "1inch": 19.8, "xxx": 0, "yyy": -2, "zzz": "abc", "gbp": 0.83 } }""";

        // Act
        EuroRates read = EuroRatesReader.Read(json);

        // Assert
        read.Count.Should().Be(2);
        read.Rates.Convert(new Money(100m, EUR), GBP).Should().Be(new Money(83m, GBP));
    }

    [Theory]
    [InlineData("""<html><body>Bad gateway</body></html>""")]
    [InlineData("""{ "date": "2026-11-30", "usd": { "eur": 0.91 } }""")]
    [InlineData("""{ "eur": { "usd": 1.1 } }""")]
    [InlineData("""{ "date": "2026-11-30", "eur": { "1inch": 19.8 } }""")]
    public void Read_ADocumentWithoutEuroRates_IsRefused(string json)
    {
        // Act — an error page, another base, no date, no rate at all: none may replace good rates.
        Func<EuroRates> read = () => EuroRatesReader.Read(json);

        // Assert
        read.Should().ThrowExactly<InvalidDataException>();
    }
}
