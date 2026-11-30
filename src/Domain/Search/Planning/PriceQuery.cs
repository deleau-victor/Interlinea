using Domain.Fares;

namespace Domain.Search.Planning;

/// <summary>One search sent to Google Flights: a route, its dates, and optional time bounds.</summary>
/// <remarks>
/// A round trip carries return dates and may carry return time bounds; a one-way carries
/// neither, since there is no way back to search.
/// </remarks>
/// <exception cref="ArgumentException">
/// A round trip without return dates, a one-way with return dates, or a return bound on a one-way.
/// </exception>
public sealed record PriceQuery(
    Route Route,
    TripType TripType,
    DateRange Departure,
    DateRange? Return,
    BaggageOption Baggage)
{
    /// <summary>One way or round trip.</summary>
    public TripType TripType { get; } = TripType;

    /// <summary>The dates the way back may leave on: set for a round trip only.</summary>
    public DateRange? Return { get; } = (TripType == TripType.RoundTrip) == (Return is not null)
        ? Return
        : throw new ArgumentException("A round trip has return dates, a one-way has none.", nameof(Return));

    public TimeOnly? DepartAfter { get; init; }
    public TimeOnly? ArriveBefore { get; init; }

    /// <summary>The earliest local time the way back may leave at: round trip only.</summary>
    public TimeOnly? ReturnDepartAfter { get; init => field = OnlyOnARoundTrip(value, nameof(ReturnDepartAfter)); }

    /// <summary>The latest local time the way back may land at: round trip only.</summary>
    public TimeOnly? ReturnArriveBefore { get; init => field = OnlyOnARoundTrip(value, nameof(ReturnArriveBefore)); }

    private TimeOnly? OnlyOnARoundTrip(TimeOnly? bound, string name) =>
        bound is null || TripType == TripType.RoundTrip
            ? bound
            : throw new ArgumentException("A one-way has no way back to bound.", name);
}
