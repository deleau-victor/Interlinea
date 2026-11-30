using Domain.Search.Planning;

namespace Domain.UnitTests.Search.Planning;

public sealed class PriceQueryTests
{
    private static readonly Route ParisToMadrid = new("CDG", "MAD");
    private static readonly DateRange First = DateRange.Unique(new DateOnly(2026, 12, 1));
    private static readonly DateRange Twentieth = DateRange.Unique(new DateOnly(2026, 12, 20));

    private static PriceQuery OneWay() => new(ParisToMadrid, TripType.OneWay, First, null, BaggageOption.CabinOnly);

    [Fact]
    public void Constructor_ARoundTripWithoutReturnDates_ThrowsArgumentException()
    {
        // Arrange & Act
        Func<PriceQuery> query = () => new PriceQuery(ParisToMadrid, TripType.RoundTrip, First, null, BaggageOption.CabinOnly);

        // Assert
        query.Should().ThrowExactly<ArgumentException>().Which.ParamName.Should().Be(nameof(PriceQuery.Return));
    }

    [Fact]
    public void Constructor_AOneWayWithReturnDates_ThrowsArgumentException()
    {
        // Arrange & Act
        Func<PriceQuery> query = () => new PriceQuery(ParisToMadrid, TripType.OneWay, First, Twentieth, BaggageOption.CabinOnly);

        // Assert
        query.Should().ThrowExactly<ArgumentException>().Which.ParamName.Should().Be(nameof(PriceQuery.Return));
    }

    [Fact]
    public void ReturnDepartAfter_OnAOneWay_ThrowsArgumentException()
    {
        // Arrange & Act — a bound on a way back that is not searched.
        Func<PriceQuery> query = () => OneWay() with { ReturnDepartAfter = new TimeOnly(10, 0) };

        // Assert
        query.Should().ThrowExactly<ArgumentException>().Which.ParamName.Should().Be(nameof(PriceQuery.ReturnDepartAfter));
    }

    [Fact]
    public void ReturnArriveBefore_OnAOneWay_ThrowsArgumentException()
    {
        // Arrange & Act
        Func<PriceQuery> query = () => OneWay() with { ReturnArriveBefore = new TimeOnly(10, 0) };

        // Assert
        query.Should().ThrowExactly<ArgumentException>().Which.ParamName.Should().Be(nameof(PriceQuery.ReturnArriveBefore));
    }

    [Fact]
    public void ReturnBounds_OnARoundTrip_AreKept()
    {
        // Arrange & Act
        PriceQuery query = new(ParisToMadrid, TripType.RoundTrip, First, Twentieth, BaggageOption.CabinOnly)
        {
            ReturnDepartAfter = new TimeOnly(16, 0),
            ReturnArriveBefore = new TimeOnly(22, 0),
        };

        // Assert
        query.ReturnDepartAfter.Should().Be(new TimeOnly(16, 0));
        query.ReturnArriveBefore.Should().Be(new TimeOnly(22, 0));
    }
}
