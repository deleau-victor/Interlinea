using Domain.Search.Ranking;

namespace Domain.UnitTests.Search.Ranking;

public sealed class RankingWeightsTests
{
    [Theory]
    [InlineData(-1, 0, 0, nameof(RankingWeights.PerDoubledDuration))]
    [InlineData(0, -1, 0, nameof(RankingWeights.PerStop))]
    [InlineData(0, 0, -1, nameof(RankingWeights.PerSelfTransfer))]
    public void Constructor_WithANegativeWeight_ThrowsArgumentOutOfRangeException(
        int perDoubledDuration, int perStop, int perSelfTransfer, string refused)
    {
        // Arrange & Act — a negative weight would reward the very inconvenience it prices:
        // more stops, a better rank.
        Func<RankingWeights> weights = () => new RankingWeights(perDoubledDuration, perStop, perSelfTransfer, EUR);

        // Assert
        weights.Should().ThrowExactly<ArgumentOutOfRangeException>().Which.ParamName.Should().Be(refused);
    }

    [Fact]
    public void Constructor_WithEveryWeightAtZero_IsAccepted()
    {
        // Arrange & Act — a traveller who only cares about the price.
        Func<RankingWeights> weights = () => new RankingWeights(0m, 0m, 0m, EUR);

        // Assert
        weights.Should().NotThrow();
    }
}
