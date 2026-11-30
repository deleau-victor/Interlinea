using Domain.TravelRules;

namespace Domain.UnitTests.TravelRules;

/// <remarks>
/// <see cref="Flights.Policy"/> counts a hotel night from ten hours of wait, and its night runs
/// from 00:00 to 05:00. Every instant here is in December 2026, in UTC unless stated otherwise.
/// </remarks>
public sealed class ConnectionPolicyTests
{
    private static readonly ConnectionPolicy Policy = Flights.Policy;

    private static DateTimeOffset At(int day, int hour, int minute = 0, int offsetHours = 0) =>
        new(2026, 12, day, hour, minute, 0, TimeSpan.FromHours(offsetHours));

    private static TimeSpan Hours(double hours) => TimeSpan.FromHours(hours);

    /// <summary>The values of <see cref="Flights.Policy"/>, each overridable by name.</summary>
    private static ConnectionPolicy Build(
        TimeSpan? selfTransferCabinOnly = null,
        TimeSpan? selfTransferCheckedBag = null,
        TimeSpan? maxLayover = null,
        TimeSpan? overnightThreshold = null,
        TimeOnly? nightStart = null,
        TimeOnly? nightEnd = null) => new(
        selfTransferCabinOnly ?? Hours(2),
        selfTransferCheckedBag ?? Hours(4),
        maxLayover ?? Hours(24),
        overnightThreshold ?? Hours(10),
        nightStart ?? new TimeOnly(0, 0),
        nightEnd ?? new TimeOnly(5, 0),
        new Money(80m, "EUR"),
        new Money(45m, "EUR"));

    // —————————————————————— SPENDS THE NIGHT TESTS ——————————————————————

    [Fact]
    public void SpendsTheNight_ForALongWaitInTheDay_IsFalse()
    {
        // Arrange & Act — eleven hours, from 08:00 to 19:00: the duration alone says yes.
        bool spendsTheNight = Policy.SpendsTheNight(At(1, 8), At(1, 19));

        // Assert
        spendsTheNight.Should().BeFalse();
    }

    [Fact]
    public void SpendsTheNight_ForALongWaitHoldingTheNight_IsTrue()
    {
        // Arrange & Act — eleven hours, from 22:00 to 09:00.
        bool spendsTheNight = Policy.SpendsTheNight(At(1, 22), At(2, 9));

        // Assert
        spendsTheNight.Should().BeTrue();
    }

    [Fact]
    public void SpendsTheNight_ForAShortWaitHoldingTheNight_IsFalse()
    {
        // Arrange & Act — 22:00 to 06:00 holds the night, but eight hours are spent in the
        // terminal: the night alone says yes.
        bool spendsTheNight = Policy.SpendsTheNight(At(1, 22), At(2, 6));

        // Assert
        spendsTheNight.Should().BeFalse();
    }

    [Fact]
    public void SpendsTheNight_ForALongWaitStartingInTheNight_IsFalse()
    {
        // Arrange & Act — eleven hours from 01:00: the wait overlaps the night but does not
        // hold it, and the next night starts after the departure. "Overlaps" says yes.
        bool spendsTheNight = Policy.SpendsTheNight(At(1, 1), At(1, 12));

        // Assert
        spendsTheNight.Should().BeFalse();
    }

    [Fact]
    public void SpendsTheNight_LandingAsTheNightStarts_IsTrue()
    {
        // Arrange & Act — from 00:00 to 10:00: the night is held from its first minute.
        bool spendsTheNight = Policy.SpendsTheNight(At(1, 0), At(1, 10));

        // Assert
        spendsTheNight.Should().BeTrue();
    }

    [Fact]
    public void SpendsTheNight_LeavingAsTheNightEnds_IsTrue()
    {
        // Arrange & Act — from 19:00 to 05:00: the night is held to its last minute.
        bool spendsTheNight = Policy.SpendsTheNight(At(1, 19), At(2, 5));

        // Assert
        spendsTheNight.Should().BeTrue();
    }

    [Fact]
    public void SpendsTheNight_ReadsTheLocalTimeOfTheAirport()
    {
        // Arrange & Act — in Lima, from 20:00 to 07:00 local time. In UTC that is 01:00 to
        // 12:00, which does not hold a night.
        bool spendsTheNight = Policy.SpendsTheNight(At(1, 20, offsetHours: -5), At(2, 7, offsetHours: -5));

        // Assert
        spendsTheNight.Should().BeTrue();
    }

    [Fact]
    public void SpendsTheNight_WithANightCrossingMidnight_HoldsItFromTheEveBefore()
    {
        // Arrange — a night from 23:00 to 05:00; ten hours from 22:00 to 08:00 hold it.
        ConnectionPolicy policy = Build(nightStart: new TimeOnly(23, 0));

        // Act
        bool spendsTheNight = policy.SpendsTheNight(At(1, 22), At(2, 8));

        // Assert
        spendsTheNight.Should().BeTrue();
    }

    [Fact]
    public void SpendsTheNight_WithANightCrossingMidnight_LandingAfterItStarts_IsFalse()
    {
        // Arrange — the same night; ten hours from 23:30 to 09:30 miss its first half hour,
        // and the next night starts long after the departure.
        ConnectionPolicy policy = Build(nightStart: new TimeOnly(23, 0));

        // Act
        bool spendsTheNight = policy.SpendsTheNight(At(1, 23, 30), At(2, 9, 30));

        // Assert
        spendsTheNight.Should().BeFalse();
    }

    // —————————————————————— CONSTRUCTOR TESTS ——————————————————————

    [Fact]
    public void Constructor_WithNoCabinOnlyMargin_ThrowsArgumentOutOfRangeException()
    {
        // Arrange & Act
        Func<ConnectionPolicy> policy = () => Build(selfTransferCabinOnly: TimeSpan.Zero);

        // Assert
        policy.Should().ThrowExactly<ArgumentOutOfRangeException>().Which.ParamName.Should().Be("selfTransferCabinOnly");
    }

    [Fact]
    public void Constructor_WithACheckedBagMarginShorterThanTheCabinOnlyOne_ThrowsArgumentOutOfRangeException()
    {
        // Arrange & Act — a bag to recheck never takes less time than none.
        Func<ConnectionPolicy> policy = () => Build(selfTransferCabinOnly: Hours(2), selfTransferCheckedBag: Hours(1.5));

        // Assert
        policy.Should().ThrowExactly<ArgumentOutOfRangeException>().Which.ParamName.Should().Be("selfTransferCheckedBag");
    }

    [Fact]
    public void Constructor_WithEqualMargins_IsAccepted()
    {
        // Arrange & Act
        Func<ConnectionPolicy> policy = () => Build(selfTransferCabinOnly: Hours(3), selfTransferCheckedBag: Hours(3));

        // Assert
        policy.Should().NotThrow();
    }

    [Fact]
    public void Constructor_WithAMaximumLayoverShorterThanTheCheckedBagMargin_ThrowsArgumentOutOfRangeException()
    {
        // Arrange & Act — no connection could ever be long enough and short enough at once.
        Func<ConnectionPolicy> policy = () => Build(selfTransferCheckedBag: Hours(4), maxLayover: Hours(3));

        // Assert
        policy.Should().ThrowExactly<ArgumentOutOfRangeException>().Which.ParamName.Should().Be("maxLayover");
    }

    [Fact]
    public void Constructor_WithAMaximumLayoverEqualToTheCheckedBagMargin_IsAccepted()
    {
        // Arrange & Act
        Func<ConnectionPolicy> policy = () => Build(selfTransferCheckedBag: Hours(4), maxLayover: Hours(4), overnightThreshold: Hours(4));

        // Assert
        policy.Should().NotThrow();
    }

    [Fact]
    public void Constructor_WithNoOvernightThreshold_ThrowsArgumentOutOfRangeException()
    {
        // Arrange & Act
        Func<ConnectionPolicy> policy = () => Build(overnightThreshold: TimeSpan.Zero);

        // Assert
        policy.Should().ThrowExactly<ArgumentOutOfRangeException>().Which.ParamName.Should().Be("overnightThreshold");
    }

    [Fact]
    public void Constructor_WithAnOvernightThresholdBeyondTheMaximumLayover_ThrowsArgumentOutOfRangeException()
    {
        // Arrange & Act — a night no allowed connection could ever reach.
        Func<ConnectionPolicy> policy = () => Build(maxLayover: Hours(24), overnightThreshold: Hours(25));

        // Assert
        policy.Should().ThrowExactly<ArgumentOutOfRangeException>().Which.ParamName.Should().Be("overnightThreshold");
    }

    [Fact]
    public void Constructor_WithAnOvernightThresholdEqualToTheMaximumLayover_IsAccepted()
    {
        // Arrange & Act
        Func<ConnectionPolicy> policy = () => Build(maxLayover: Hours(24), overnightThreshold: Hours(24));

        // Assert
        policy.Should().NotThrow();
    }

    [Fact]
    public void Constructor_WithAnEmptyNight_ThrowsArgumentException()
    {
        // Arrange & Act — a night from 00:00 to 00:00 is held by every wait, which would count a
        // hotel for ten hours in the day.
        Func<ConnectionPolicy> policy = () => Build(nightStart: new TimeOnly(0, 0), nightEnd: new TimeOnly(0, 0));

        // Assert
        policy.Should().ThrowExactly<ArgumentException>().Which.ParamName.Should().Be("nightEnd");
    }

    // —————————————————————— AIRPORT OVERRIDES AND TRANSFERS TESTS ——————————————————————

    private static readonly (AirportCode, BaggageOption) RoissyWithABag = (new AirportCode("CDG"), BaggageOption.CheckedBaggages);

    private static AirportTransfer Transfer(string from, string to) =>
        new(new AirportCode(from), new AirportCode(to), TimeSpan.FromMinutes(75), new Money(25m, "EUR"));

    [Fact]
    public void AirportOverrides_WithNoMargin_ThrowsArgumentOutOfRangeException()
    {
        // Arrange & Act
        Func<ConnectionPolicy> policy = () => Policy with
        {
            AirportOverrides = new Dictionary<(AirportCode, BaggageOption), TimeSpan> { [RoissyWithABag] = TimeSpan.Zero },
        };

        // Assert
        policy.Should().ThrowExactly<ArgumentOutOfRangeException>().Which.ParamName.Should().Be(nameof(ConnectionPolicy.AirportOverrides));
    }

    [Fact]
    public void AirportOverrides_BeyondTheMaximumLayover_ThrowsArgumentOutOfRangeException()
    {
        // Arrange & Act
        Func<ConnectionPolicy> policy = () => Policy with
        {
            AirportOverrides = new Dictionary<(AirportCode, BaggageOption), TimeSpan> { [RoissyWithABag] = Hours(25) },
        };

        // Assert
        policy.Should().ThrowExactly<ArgumentOutOfRangeException>().Which.ParamName.Should().Be(nameof(ConnectionPolicy.AirportOverrides));
    }

    [Fact]
    public void AirportOverrides_EqualToTheMaximumLayover_IsAccepted()
    {
        // Arrange & Act
        Func<ConnectionPolicy> policy = () => Policy with
        {
            AirportOverrides = new Dictionary<(AirportCode, BaggageOption), TimeSpan> { [RoissyWithABag] = Hours(24) },
        };

        // Assert
        policy.Should().NotThrow();
    }

    [Fact]
    public void AirportOverrides_AreCopied()
    {
        // Arrange
        var overrides = new Dictionary<(AirportCode, BaggageOption), TimeSpan> { [RoissyWithABag] = Hours(5) };
        ConnectionPolicy policy = Policy with { AirportOverrides = overrides };

        // Act — the dictionary the policy was given changes afterwards.
        overrides[RoissyWithABag] = Hours(6);

        // Assert
        policy.MinimumSelfTransfer(new AirportCode("CDG"), new AirportCode("CDG"), BaggageOption.CheckedBaggages)
              .Should().Be(Hours(5));
    }

    [Fact]
    public void Transfers_WithTwoRoutesForTheSamePair_ThrowsArgumentException()
    {
        // Arrange & Act — which of the two would a connection pay for?
        Func<ConnectionPolicy> policy = () => Policy with { Transfers = [Transfer("CDG", "ORY"), Transfer("CDG", "ORY")] };

        // Assert
        policy.Should().ThrowExactly<ArgumentException>().Which.ParamName.Should().Be(nameof(ConnectionPolicy.Transfers));
    }

    [Fact]
    public void Transfers_BetweenDistinctPairsOfAirports_AreAccepted()
    {
        // Arrange & Act — both ways between Roissy and Orly, and Roissy to Beauvais: two routes
        // share their origin, two their destination, none both.
        Func<ConnectionPolicy> policy = () => Policy with
        {
            Transfers = [Transfer("CDG", "ORY"), Transfer("ORY", "CDG"), Transfer("CDG", "BVA"), Transfer("BVA", "ORY")],
        };

        // Assert
        policy.Should().NotThrow();
    }

    [Fact]
    public void Transfers_AreCopied()
    {
        // Arrange
        List<AirportTransfer> transfers = [Transfer("CDG", "ORY")];
        ConnectionPolicy policy = Policy with { Transfers = transfers };

        // Act
        transfers.Add(Transfer("ORY", "CDG"));

        // Assert
        policy.Transfers.Should().Equal(Transfer("CDG", "ORY"));
    }
}
