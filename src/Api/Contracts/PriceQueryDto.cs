using Domain.Fares;
using Domain.Search.Planning;

namespace Api.Contracts;

/// <summary>One search to run on Google Flights, as the worker receives it.</summary>
internal sealed record PriceQueryDto(
    string From,
    string To,
    TripType TripType,
    DateOnly DepartureFrom,
    DateOnly DepartureTo,
    DateOnly? ReturnFrom,
    DateOnly? ReturnTo,
    BaggageOption Baggage,
    TimeOnly? DepartAfter = null,
    TimeOnly? ArriveBefore = null,
    TimeOnly? ReturnDepartAfter = null,
    TimeOnly? ReturnArriveBefore = null)
{
    public PriceQuery ToDomain() =>
        new PriceQuery(
            new Domain.Common.Route(new AirportCode(ContractJson.Required(From, nameof(From))), new AirportCode(ContractJson.Required(To, nameof(To)))),
            TripType,
            new DateRange(DepartureFrom, DepartureTo),
            ReturnFrom is { } from && ReturnTo is { } to ? new DateRange(from, to) : null,
            Baggage)
        {
            DepartAfter = DepartAfter,
            ArriveBefore = ArriveBefore,
            ReturnDepartAfter = ReturnDepartAfter,
            ReturnArriveBefore = ReturnArriveBefore,
        };

    public static PriceQueryDto Of(PriceQuery query) =>
        new(query.Route.From.Value, query.Route.To.Value, query.TripType,
            query.Departure.From, query.Departure.To, query.Return?.From, query.Return?.To, query.Baggage,
            query.DepartAfter, query.ArriveBefore, query.ReturnDepartAfter, query.ReturnArriveBefore);
}
