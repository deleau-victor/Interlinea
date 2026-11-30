namespace Domain.UnitTests.Common;

/// <remarks>Every date here is in December 2026, so the ranges name days of the month.</remarks>
public sealed class DateRangeTests
{
    private static DateRange Days(int from, int to) => new(new DateOnly(2026, 12, from), new DateOnly(2026, 12, to));

    // —————————————————————— COVERS TESTS ——————————————————————

    [Fact]
    public void Covers_TheSameRange_IsTrue()
    {
        // Arrange & Act & Assert
        Days(1, 3).Covers(Days(1, 3)).Should().BeTrue();
    }

    [Fact]
    public void Covers_AStrictlyNarrowerRange_IsTrue()
    {
        // Arrange & Act & Assert — the reverse question would be false: covering is not symmetric.
        Days(1, 5).Covers(Days(2, 3)).Should().BeTrue();
    }

    [Fact]
    public void Covers_ARangeThatOverrunsOnTheRight_IsFalse()
    {
        // Arrange & Act & Assert — the starts alone would say yes: 1st ≤ 2nd.
        Days(1, 3).Covers(Days(2, 5)).Should().BeFalse();
    }

    [Fact]
    public void Covers_ARangeThatOverrunsOnTheLeft_IsFalse()
    {
        // Arrange & Act & Assert — the ends alone would say yes: 5th ≥ 3rd.
        Days(2, 5).Covers(Days(1, 3)).Should().BeFalse();
    }

    [Fact]
    public void Covers_ADisjointRange_IsFalse()
    {
        // Arrange & Act & Assert
        Days(1, 3).Covers(Days(20, 22)).Should().BeFalse();
    }
}
