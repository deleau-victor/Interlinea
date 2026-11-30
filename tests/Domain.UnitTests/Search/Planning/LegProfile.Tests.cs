using Domain.Search.Planning.Partitions;

namespace Domain.UnitTests.Search.Planning;

public sealed class LegProfileTests
{
    private static LegProfile Counted(int journeys, int days) => new(null, null, journeys, days);

    [Fact]
    public void CompareFrequency_TwoOverSixAgainstOneOverThree_IsEqual()
    {
        // Arrange & Act — the same frequency, counted differently.
        int comparison = Counted(2, 6).CompareFrequency(Counted(1, 3));

        // Assert
        comparison.Should().Be(0);
    }

    [Fact]
    public void CompareFrequency_OneOverThreeAgainstOneOverTwo_IsLower()
    {
        // Arrange & Act — a third of a flight a day against half of one: comparing the journey
        // counts alone (1 against 1) would call them equal.
        int comparison = Counted(1, 3).CompareFrequency(Counted(1, 2));

        // Assert
        comparison.Should().BeNegative();
    }

    [Fact]
    public void CompareFrequency_FourOverOneAgainstOneOverOne_IsHigher()
    {
        // Arrange & Act
        int comparison = Counted(4, 1).CompareFrequency(Counted(1, 1));

        // Assert
        comparison.Should().BePositive();
    }

    [Fact]
    public void CompareFrequency_FewerJourneysOverFewerDays_CanBeHigher()
    {
        // Arrange & Act — 3 over 2 days (1.5 a day) against 4 over 4 (1 a day): comparing the
        // journey counts alone would get it backwards.
        int comparison = Counted(3, 2).CompareFrequency(Counted(4, 4));

        // Assert
        comparison.Should().BePositive();
    }

    [Fact]
    public void Constructor_WithANegativeJourneyCount_ThrowsArgumentOutOfRangeException()
    {
        // Arrange & Act
        Func<LegProfile> profile = () => Counted(-1, 3);

        // Assert
        profile.Should().ThrowExactly<ArgumentOutOfRangeException>().Which.ParamName.Should().Be(nameof(LegProfile.Journeys));
    }

    [Fact]
    public void Constructor_WithNoDay_ThrowsArgumentOutOfRangeException()
    {
        // Arrange & Act
        Func<LegProfile> profile = () => Counted(0, 0);

        // Assert
        profile.Should().ThrowExactly<ArgumentOutOfRangeException>().Which.ParamName.Should().Be(nameof(LegProfile.Days));
    }

    [Fact]
    public void FlightsPerDay_IsTheJourneysOverTheDays()
    {
        // Arrange & Act & Assert — for display only.
        Counted(3, 2).FlightsPerDay.Should().Be(1.5);
    }
}
