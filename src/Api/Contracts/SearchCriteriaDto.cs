using Domain.Search;

namespace Api.Contracts;

/// <summary>What the traveller asks for, as <c>POST /searches</c> receives it and the base keeps it.</summary>
internal sealed record SearchCriteriaDto(
    IReadOnlyList<string> Origins,
    string Destination,
    DateOnly DepartureFrom,
    DateOnly DepartureTo,
    IReadOnlyList<int> Nights,
    IReadOnlyList<DayOfWeek> DepartureDays,
    IReadOnlyList<DayOfWeek> ReturnDays,
    BaggageOption Baggage,
    string Currency,
    ReturnAirportOption ReturnAirport = ReturnAirportOption.SameCity)
{
    /// <exception cref="ArgumentException">A member is missing, or the domain refuses the request.</exception>
    public SearchRequest ToDomain(DateTimeOffset requestedAt) =>
        new(ContractJson.Required(Origins, nameof(Origins)).Select(origin => new AirportCode(origin)),
            new AirportCode(ContractJson.Required(Destination, nameof(Destination))),
            new DateRange(DepartureFrom, DepartureTo),
            ContractJson.Required(Nights, nameof(Nights)),
            ContractJson.Required(DepartureDays, nameof(DepartureDays)),
            ContractJson.Required(ReturnDays, nameof(ReturnDays)),
            Baggage,
            new CurrencyCode(ContractJson.Required(Currency, nameof(Currency))),
            requestedAt,
            ReturnAirport);

    /// <summary>Sets come out sorted, so that the same request always reads the same.</summary>
    public static SearchCriteriaDto Of(SearchRequest request) =>
        new([.. request.Origins.Select(origin => origin.Value).Order(StringComparer.Ordinal)],
            request.Destination.Value,
            request.DepartureWindow.From,
            request.DepartureWindow.To,
            [.. request.Nights.Order()],
            [.. request.DepartureDays.Order()],
            [.. request.ReturnDays.Order()],
            request.Baggage,
            request.Currency.Value,
            request.ReturnAirport);
}
