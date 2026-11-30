using Domain.Search.Ranking;
using Domain.TravelRules;

namespace Api.Orchestration;

/// <summary>
/// The rules a search is composed and ranked with, from the <c>SearchRules</c> section. Every
/// amount is in <see cref="Currency"/> and converted to the currency of each search.
/// </summary>
internal sealed class SearchRulesOptions
{
    public const string Section = "SearchRules";

    public string Currency { get; set; } = "";

    /// <summary>How many of the best sightings get their booking panel read.</summary>
    public int VerifyTopN { get; set; }

    public decimal PerDoubledDuration { get; set; }

    public decimal PerStop { get; set; }

    public decimal PerSelfTransfer { get; set; }

    public TimeSpan SelfTransferCabinOnly { get; set; }

    public TimeSpan SelfTransferCheckedBag { get; set; }

    public TimeSpan MaxLayover { get; set; }

    public TimeSpan OvernightThreshold { get; set; }

    public TimeOnly NightStart { get; set; }

    public TimeOnly NightEnd { get; set; }

    public decimal EstimatedHotelNight { get; set; }

    /// <summary>The checked bag bought as an option, once per ticket that does not include one.</summary>
    public decimal EstimatedCheckedBag { get; set; }

    private CurrencyCode Base => new(Currency);

    /// <exception cref="ArgumentException">A value the domain refuses: the Api must not start with it.</exception>
    public ConnectionPolicy Connections() => new(
        SelfTransferCabinOnly, SelfTransferCheckedBag, MaxLayover, OvernightThreshold, NightStart, NightEnd,
        new Money(EstimatedHotelNight, Base), new Money(EstimatedCheckedBag, Base));

    /// <summary>
    /// The weights in the currency of a search: the ranker adds them to prices in that currency.
    /// </summary>
    /// <exception cref="InvalidOperationException">No rate converts the configured currency to <paramref name="currency"/>.</exception>
    public RankingWeights WeightsIn(CurrencyCode currency, ExchangeRates rates)
    {
        decimal In(decimal weight) => rates.Convert(new Money(weight, Base), currency).Amount;
        return new RankingWeights(In(PerDoubledDuration), In(PerStop), In(PerSelfTransfer), currency);
    }

    /// <summary>Whether a search in <paramref name="currency"/> can be priced and ranked with today's rates.</summary>
    public bool CanPriceIn(CurrencyCode currency, ExchangeRates rates)
    {
        try
        {
            _ = WeightsIn(currency, rates);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Every value the domain accepts: checked as the Api starts.</summary>
    public bool IsValid()
    {
        try
        {
            _ = Connections();
            _ = new RankingWeights(PerDoubledDuration, PerStop, PerSelfTransfer, Base);
            return VerifyTopN >= 1;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
