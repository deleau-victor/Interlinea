namespace Domain.UnitTests.Fares;

public sealed class TicketTests
{
    // —————————————————————— CONSTRUCTOR TESTS ——————————————————————

    [Fact]
    public void Constructor_WithoutAnyJourney_ThrowsArgumentException()
    {
        // Arrange & Act
        Func<Ticket> ticket = () => Flights.Ticket(110m, "EUR");

        // Assert
        ticket.Should()
              .ThrowExactly<ArgumentException>().Which.ParamName
              .Should()
              .Be(nameof(Ticket.Journeys));
    }

    [Fact]
    public void Constructor_WithThreeJourneys_ThrowsArgumentException()
    {
        // Arrange & Act
        Func<Ticket> ticket = () => Flights.Ticket(
            110m,
            "EUR",
            Flights.Journey("CDG", "MAD", Flights.Outbound, duration: 2),
            Flights.Journey("MAD", "CDG", Flights.Inbound, duration: 2),
            Flights.Journey("CDG", "MAD", Flights.Inbound.AddDays(1), duration: 2));

        // Assert
        ticket.Should()
              .ThrowExactly<ArgumentException>().Which.ParamName
              .Should()
              .Be(nameof(Ticket.Journeys));
    }

    [Fact]
    public void Constructor_WithAReturnLeavingBeforeTheOutboundLands_ThrowsArgumentException()
    {
        // Arrange
        Journey outbound = Flights.Journey("CDG", "LIM", Flights.Outbound);
        Journey tooEarly = Flights.Journey("LIM", "CDG", Flights.Outbound.AddHours(5));

        // Act
        Func<Ticket> ticket = () => Flights.Ticket(110m, "EUR", outbound, tooEarly);

        // Assert
        ticket.Should()
              .ThrowExactly<ArgumentException>().Which.ParamName
              .Should()
              .Be(nameof(Ticket.Journeys));
    }

    // —————————————————————— BAGGAGE TESTS ——————————————————————

    [Theory]
    [InlineData(BaggageOption.CabinOnly, false, true)]
    [InlineData(BaggageOption.CabinOnly, true, true)]
    [InlineData(BaggageOption.CheckedBaggages, false, false)]
    [InlineData(BaggageOption.CheckedBaggages, true, true)]
    public void Includes_TheRequestedBaggage_DependsOnTheFareOnlyForACheckedBag(
        BaggageOption baggage, bool checkedBagIncluded, bool expected)
    {
        // Arrange — the first row refutes "the fare includes a bag", the third "always true",
        // the fourth "the traveller travels light": only the disjunction gives this table.
        Ticket ticket = Flights.Ticket(110m, "EUR", Flights.Journey("CDG", "MAD", Flights.Outbound, duration: 2))
            with
        { CheckedBagIncluded = checkedBagIncluded };

        // Act
        bool includes = ticket.Includes(baggage);

        // Assert
        includes.Should().Be(expected);
    }

    // —————————————————————— FRESHNESS TESTS ——————————————————————

    private static readonly TimeSpan OneDay = TimeSpan.FromDays(1);

    private static Ticket ObservedAt(DateTimeOffset observedAt) =>
        Flights.Ticket(110m, "EUR", Flights.Journey("CDG", "MAD", Flights.Outbound, duration: 2)) with { ObservedAt = observedAt };

    [Fact]
    public void IsFresh_ObservedExactlyTheTimeToLiveAgo_IsTrue()
    {
        // Arrange & Act
        bool fresh = ObservedAt(Flights.ObservedAt).IsFresh(Flights.ObservedAt + OneDay, OneDay);

        // Assert
        fresh.Should().BeTrue();
    }

    [Fact]
    public void IsFresh_ObservedOneTickLongerAgo_IsFalse()
    {
        // Arrange & Act
        bool fresh = ObservedAt(Flights.ObservedAt).IsFresh(Flights.ObservedAt + OneDay + TimeSpan.FromTicks(1), OneDay);

        // Assert
        fresh.Should().BeFalse();
    }

    [Fact]
    public void IsFresh_ObservedAfterNow_IsTrue()
    {
        // Arrange & Act — observed by another search after this one started: the most recent
        // price there is, not a suspect one.
        bool fresh = ObservedAt(Flights.ObservedAt + TimeSpan.FromMinutes(2)).IsFresh(Flights.ObservedAt, OneDay);

        // Assert
        fresh.Should().BeTrue();
    }
}
