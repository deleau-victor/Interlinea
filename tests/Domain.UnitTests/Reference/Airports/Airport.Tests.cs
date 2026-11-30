using Domain.Reference.Airports;

namespace Domain.UnitTests.Reference.Airports;

public sealed class AirportTests
{
    private static Airport Get(string code) => Flights.Airports.Get(new AirportCode(code));

    [Fact]
    public void At_CarriesTheOffsetOfTheAirport()
    {
        // Arrange & Act — 23:30 in Lima is 04:30 the next day in UTC.
        DateTimeOffset at = Get("LIM").At(new DateOnly(2026, 12, 20), new TimeOnly(23, 30));

        // Assert
        at.Offset.Should().Be(TimeSpan.FromHours(-5));
    }

    [Fact]
    public void At_CarriesTheSummerOffsetInSummer()
    {
        // Arrange & Act — Paris is +01:00 in winter, +02:00 in July: a fixed offset is wrong half the year.
        DateTimeOffset at = Get("CDG").At(new DateOnly(2026, 7, 14), new TimeOnly(10, 0));

        // Assert
        at.Offset.Should().Be(TimeSpan.FromHours(2));
    }
}
