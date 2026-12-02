using Domain.Reference.Airports;
using Domain.Search.Planning;

namespace Api.Contracts;

/// <summary>A price Google displayed on a results page: no seller, no booking link.</summary>
internal sealed record SightingDto(IReadOnlyList<JourneyDto> Journeys, MoneyDto Price)
{
    /// <inheritdoc cref="SegmentDto.ToDomain"/>
    public PriceSighting ToDomain(AirportCatalog airports) =>
        new([.. ContractJson.Required(Journeys, nameof(Journeys)).Select(journey => journey.ToDomain(airports))],
            ContractJson.Required(Price, nameof(Price)).ToDomain());

    public static SightingDto Of(PriceSighting sighting) =>
        new([.. sighting.Journeys.Select(JourneyDto.Of)], MoneyDto.Of(sighting.Price));
}
