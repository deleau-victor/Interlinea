namespace Domain.UnitTests.Fares;

public sealed class JourneyTests
{
    [Fact]
    public void DepartureDate_IsTheLocalDateAtTheDepartureAirport()
    {
        // Arrange — Lima on the 20th at 23:30 local time, already the 21st at 04:30 in UTC.
        Journey journey = Flights.Journey("LIM", "MAD", Flights.At("LIM", 20, 23, 30), Flights.At("MAD", 21, 17, 30));

        // Act
        DateOnly departureDate = journey.DepartureDate;

        // Assert
        departureDate.Should().Be(new DateOnly(2026, 12, 20));
    }
}
