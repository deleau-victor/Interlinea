using Domain.TravelRules;

namespace Domain.UnitTests.TravelRules;

public sealed class AirportTransferTests
{
    private static AirportTransfer Transfer(string from, string to, TimeSpan duration) =>
        new(new AirportCode(from), new AirportCode(to), duration, new Money(25m, "EUR"));

    [Fact]
    public void Constructor_ToTheAirportItLeavesFrom_ThrowsArgumentException()
    {
        // Arrange & Act — Roissy to Roissy is no transfer.
        Func<AirportTransfer> transfer = () => Transfer("CDG", "CDG", TimeSpan.FromMinutes(75));

        // Assert
        transfer.Should().ThrowExactly<ArgumentException>().Which.ParamName.Should().Be(nameof(AirportTransfer.To));
    }

    [Fact]
    public void Constructor_WithNoDuration_ThrowsArgumentOutOfRangeException()
    {
        // Arrange & Act
        Func<AirportTransfer> transfer = () => Transfer("CDG", "ORY", TimeSpan.Zero);

        // Assert
        transfer.Should().ThrowExactly<ArgumentOutOfRangeException>().Which.ParamName.Should().Be(nameof(AirportTransfer.Duration));
    }

    [Fact]
    public void Constructor_WithANegativeDuration_ThrowsArgumentOutOfRangeException()
    {
        // Arrange & Act
        Func<AirportTransfer> transfer = () => Transfer("CDG", "ORY", TimeSpan.FromMinutes(-75));

        // Assert
        transfer.Should().ThrowExactly<ArgumentOutOfRangeException>().Which.ParamName.Should().Be(nameof(AirportTransfer.Duration));
    }
}
