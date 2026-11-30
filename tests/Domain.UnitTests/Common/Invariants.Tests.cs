using Domain.Search;
using Domain.Search.Planning.Partitions;

namespace Domain.UnitTests.Common;

/// <summary>
/// The doors around the constructor. A positional record keeps an <c>init</c> accessor on every
/// property it does not redeclare: <c>range with { From = later }</c> would skip the check that
/// <c>To</c> is not before <c>From</c>. And <c>default</c> of a code struct never ran its
/// constructor at all.
/// </summary>
public sealed class InvariantsTests
{
    /// <summary>Every property an invariant reads, on each side of the comparison.</summary>
    public static TheoryData<Type, string> ValidatedProperties => new()
    {
        { typeof(DateRange), nameof(DateRange.From) },
        { typeof(DateRange), nameof(DateRange.To) },
        { typeof(Segment), nameof(Segment.From) },
        { typeof(Segment), nameof(Segment.To) },
        { typeof(Segment), nameof(Segment.DepartureAt) },
        { typeof(Segment), nameof(Segment.ArrivalAt) },
        { typeof(TripCandidate), nameof(TripCandidate.Origin) },
        { typeof(TripCandidate), nameof(TripCandidate.Destination) },
        { typeof(TripCandidate), nameof(TripCandidate.Departure) },
        { typeof(TripCandidate), nameof(TripCandidate.Return) },
        { typeof(ProbePolicy), nameof(ProbePolicy.OneWaysOnlyBelowKm) },
        { typeof(ProbePolicy), nameof(ProbePolicy.RoundTripOnlyAboveKm) },
    };

    [Theory]
    [MemberData(nameof(ValidatedProperties))]
    public void ValidatedProperty_HasNoSetter(Type type, string property)
    {
        // Arrange & Act — an init accessor is a setter to reflection: it is what with-expressions call.
        var setter = type.GetProperty(property)!.SetMethod;

        // Assert
        setter.Should().BeNull($"{type.Name}.{property} is checked against another property at construction");
    }

    [Fact]
    public void DefaultAirportCode_Value_ThrowsInvalidOperationException()
    {
        // Arrange & Act
        Func<string> value = () => default(AirportCode).Value;

        // Assert
        value.Should().ThrowExactly<InvalidOperationException>();
    }

    [Fact]
    public void DefaultCarrierCode_Value_ThrowsInvalidOperationException()
    {
        // Arrange & Act
        Func<string> value = () => default(CarrierCode).Value;

        // Assert
        value.Should().ThrowExactly<InvalidOperationException>();
    }

    [Fact]
    public void DefaultCityCode_Value_ThrowsInvalidOperationException()
    {
        // Arrange & Act
        Func<string> value = () => default(CityCode).Value;

        // Assert
        value.Should().ThrowExactly<InvalidOperationException>();
    }

    [Fact]
    public void DefaultCountryCode_Value_ThrowsInvalidOperationException()
    {
        // Arrange & Act
        Func<string> value = () => default(CountryCode).Value;

        // Assert
        value.Should().ThrowExactly<InvalidOperationException>();
    }
}
