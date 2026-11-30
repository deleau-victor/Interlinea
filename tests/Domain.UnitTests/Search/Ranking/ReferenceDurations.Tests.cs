using Domain.Search.Ranking;

namespace Domain.UnitTests.Search.Ranking;

public sealed class ReferenceDurationsTests
{
    private static TimeSpan Hours(double hours) => TimeSpan.FromHours(hours);

    [Theory]
    [InlineData(0, 10, "outbound")]
    [InlineData(-1, 10, "outbound")]
    [InlineData(12, 0, "inbound")]
    [InlineData(12, -1, "inbound")]
    public void Constructor_WithADurationThatIsNotPositive_ThrowsArgumentOutOfRangeException(double outbound, double inbound, string refused)
    {
        // Arrange & Act — every trip is weighed as a multiple of the reference: zero would divide by nothing.
        Func<ReferenceDurations> reference = () => new ReferenceDurations(Hours(outbound), Hours(inbound));

        // Assert
        reference.Should().ThrowExactly<ArgumentOutOfRangeException>().Which.ParamName.Should().Be(refused);
    }

    [Fact]
    public void ShortestWith_TakesTheShorterOfEachDirection()
    {
        // Arrange — each holds the shorter of one direction.
        var mine = new ReferenceDurations(Hours(12), Hours(14));
        var theirs = new ReferenceDurations(Hours(13), Hours(10));

        // Act
        ReferenceDurations shortest = mine.ShortestWith(theirs);

        // Assert
        (shortest.Outbound, shortest.Inbound).Should().Be((Hours(12), Hours(10)));
    }

    [Fact]
    public void ShortestWith_AWayBackOnlyOneSideMeasured_KeepsIt()
    {
        // Arrange — one-ways only on one side.
        var oneWaysOnly = new ReferenceDurations(Hours(12), inbound: null);
        var roundTrips = new ReferenceDurations(Hours(13), Hours(10));

        // Act
        ReferenceDurations shortest = oneWaysOnly.ShortestWith(roundTrips);

        // Assert
        (shortest.Outbound, shortest.Inbound).Should().Be((Hours(12), Hours(10)));
    }
}
