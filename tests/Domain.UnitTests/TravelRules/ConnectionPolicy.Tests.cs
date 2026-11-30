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
        ConnectionPolicy policy = Policy with { NightStart = new TimeOnly(23, 0) };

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
        ConnectionPolicy policy = Policy with { NightStart = new TimeOnly(23, 0) };

        // Act
        bool spendsTheNight = policy.SpendsTheNight(At(1, 23, 30), At(2, 9, 30));

        // Assert
        spendsTheNight.Should().BeFalse();
    }
}
