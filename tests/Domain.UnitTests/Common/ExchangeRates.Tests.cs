namespace Domain.UnitTests.Common;

public sealed class ExchangeRatesTests
{
    private static Money Euros(decimal amount) => new(amount, "EUR");

    private static Money Dollars(decimal amount) => new(amount, "USD");

    [Fact]
    public void Convert_ToTheSameCurrency_ReturnsTheAmountAsIs()
    {
        // Arrange — no rate at all: none is needed.
        var rates = new ExchangeRates([]);

        // Act
        Money converted = rates.Convert(Euros(100m), "EUR");

        // Assert
        converted.Should().Be(Euros(100m));
    }

    [Fact]
    public void Convert_WithADirectRate_MultipliesByIt()
    {
        // Arrange
        var rates = new ExchangeRates([("EUR", "USD", 1.10m)]);

        // Act
        Money converted = rates.Convert(Euros(100m), "USD");

        // Assert
        converted.Should().Be(Dollars(110m));
    }

    [Fact]
    public void Convert_WithBothRates_PrefersTheDirectOne()
    {
        // Arrange — through the inverse rate, 100 EUR would be 105.26 USD.
        var rates = new ExchangeRates([("EUR", "USD", 1.10m), ("USD", "EUR", 0.95m)]);

        // Act
        Money converted = rates.Convert(Euros(100m), "USD");

        // Assert
        converted.Should().Be(Dollars(110m));
    }

    [Fact]
    public void Convert_WithOnlyTheInverseRate_DividesByIt()
    {
        // Arrange — 100 / 1.10 = 90.909…, kept to the cent.
        var rates = new ExchangeRates([("EUR", "USD", 1.10m)]);

        // Act
        Money converted = rates.Convert(Dollars(100m), "EUR");

        // Assert
        converted.Should().Be(Euros(90.91m));
    }

    [Fact]
    public void Convert_AtTheMidpoint_RoundsAwayFromZero()
    {
        // Arrange — 0.53 × 0.5 = 0.265: away from zero gives 0.27, to even and toward zero 0.26.
        var rates = new ExchangeRates([("EUR", "USD", 0.5m)]);

        // Act
        Money converted = rates.Convert(Euros(0.53m), "USD");

        // Assert
        converted.Should().Be(Dollars(0.27m));
    }

    [Fact]
    public void Convert_WithoutARate_ThrowsInvalidOperationException()
    {
        // Arrange
        var rates = new ExchangeRates([("EUR", "USD", 1.10m)]);

        // Act
        Func<Money> converted = () => rates.Convert(Euros(100m), "GBP");

        // Assert
        converted.Should().ThrowExactly<InvalidOperationException>();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_WithARateThatIsNotPositive_ThrowsArgumentOutOfRangeException(int rate)
    {
        // Arrange & Act
        Func<ExchangeRates> rates = () => new ExchangeRates([("EUR", "USD", rate)]);

        // Assert
        rates.Should().ThrowExactly<ArgumentOutOfRangeException>().Which.ParamName.Should().Be("rates");
    }
}
