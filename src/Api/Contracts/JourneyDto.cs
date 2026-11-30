using Domain.Fares;

namespace Api.Contracts;

/// <summary>A flight: times carry the offset of their own airport, as a timetable shows them.</summary>
internal sealed record SegmentDto(
    string Designator,
    string OperatingCarrier,
    IReadOnlyList<string> Codeshares,
    string From,
    string To,
    DateTimeOffset DepartureAt,
    DateTimeOffset ArrivalAt,
    Cabin Cabin,
    string? Aircraft = null,
    string? Pitch = null,
    int? Co2Grams = null,
    TimeSpan? AnnouncedDuration = null)
{
    public Segment ToDomain() =>
        new(FlightDesignator.Parse(ContractJson.Required(Designator, nameof(Designator))),
            new CarrierCode(ContractJson.Required(OperatingCarrier, nameof(OperatingCarrier))),
            [.. (Codeshares ?? []).Select(FlightDesignator.Parse)],
            new AirportCode(ContractJson.Required(From, nameof(From))),
            new AirportCode(ContractJson.Required(To, nameof(To))),
            DepartureAt,
            ArrivalAt,
            Cabin)
        {
            Aircraft = Aircraft,
            Pitch = Pitch,
            Co2Grams = Co2Grams,
            AnnouncedDuration = AnnouncedDuration,
        };

    public static SegmentDto Of(Segment segment) =>
        new(segment.Designator.ToString(), segment.OperatingCarrier.Value,
            [.. segment.Codeshares.Select(code => code.ToString())],
            segment.From.Value, segment.To.Value, segment.DepartureAt, segment.ArrivalAt, segment.Cabin,
            segment.Aircraft, segment.Pitch, segment.Co2Grams, segment.AnnouncedDuration);
}

internal sealed record JourneyDto(IReadOnlyList<SegmentDto> Segments)
{
    public Journey ToDomain() => new(ContractJson.Required(Segments, nameof(Segments)).Select(segment => segment.ToDomain()));

    public static JourneyDto Of(Journey journey) => new([.. journey.Segments.Select(SegmentDto.Of)]);
}
