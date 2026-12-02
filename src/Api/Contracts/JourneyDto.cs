using Domain.Fares;
using Domain.Reference.Airports;

namespace Api.Contracts;

/// <summary>
/// A flight as Google shows it: its times are the clocks of its own airports, with no offset.
/// The Api places them in time with its airport catalog; the worker knows no time zone.
/// </summary>
/// <param name="DepartureLocal">The departure airport's clock: "2027-12-01T23:25:00".</param>
/// <param name="ArrivalLocal">The arrival airport's clock.</param>
/// <param name="OperatedBy">
/// The operating carrier's NAME, when Google says another carrier flies it ("Level" for IB 2611):
/// Google gives no code for it. Absent, the carrier selling the flight flies it.
/// </param>
internal sealed record SegmentDto(
    string Designator,
    string OperatingCarrier,
    IReadOnlyList<string> Codeshares,
    string From,
    string To,
    DateTime DepartureLocal,
    DateTime ArrivalLocal,
    Cabin Cabin,
    string? Aircraft = null,
    string? Pitch = null,
    int? Co2Grams = null,
    TimeSpan? AnnouncedDuration = null,
    string? OperatedBy = null)
{
    /// <exception cref="ArgumentException">
    /// A member is missing or malformed, or a time carries an offset: it would be silently moved
    /// to the server's own zone on the way in.
    /// </exception>
    /// <exception cref="KeyNotFoundException">An airport the catalog does not know: its clock cannot be placed in time.</exception>
    public Segment ToDomain(AirportCatalog airports)
    {
        var from = new AirportCode(ContractJson.Required(From, nameof(From)));
        var to = new AirportCode(ContractJson.Required(To, nameof(To)));
        return new Segment(
            FlightDesignator.Parse(ContractJson.Required(Designator, nameof(Designator))),
            new CarrierCode(ContractJson.Required(OperatingCarrier, nameof(OperatingCarrier))),
            [.. (Codeshares ?? []).Select(FlightDesignator.Parse)],
            from,
            to,
            At(airports, from, DepartureLocal, nameof(DepartureLocal)),
            At(airports, to, ArrivalLocal, nameof(ArrivalLocal)),
            Cabin)
        {
            Aircraft = Aircraft,
            Pitch = Pitch,
            Co2Grams = Co2Grams,
            AnnouncedDuration = AnnouncedDuration,
        };
    }

    private static DateTimeOffset At(AirportCatalog airports, AirportCode airport, DateTime local, string name) =>
        local.Kind != DateTimeKind.Unspecified
            ? throw new ArgumentException($"'{name}' carries an offset: a segment's times are its airports' own clocks.", name)
            : airports.Get(airport).At(DateOnly.FromDateTime(local), TimeOnly.FromDateTime(local));

    /// <summary>The clocks the instants show at their own offsets: what a traveller reads at the airport.</summary>
    public static SegmentDto Of(Segment segment) =>
        new(segment.Designator.ToString(), segment.OperatingCarrier.Value,
            [.. segment.Codeshares.Select(code => code.ToString())],
            segment.From.Value, segment.To.Value, segment.DepartureAt.DateTime, segment.ArrivalAt.DateTime, segment.Cabin,
            segment.Aircraft, segment.Pitch, segment.Co2Grams, segment.AnnouncedDuration);
}

internal sealed record JourneyDto(IReadOnlyList<SegmentDto> Segments)
{
    /// <inheritdoc cref="SegmentDto.ToDomain"/>
    public Journey ToDomain(AirportCatalog airports) =>
        new(ContractJson.Required(Segments, nameof(Segments)).Select(segment => segment.ToDomain(airports)));

    public static JourneyDto Of(Journey journey) => new([.. journey.Segments.Select(SegmentDto.Of)]);
}
