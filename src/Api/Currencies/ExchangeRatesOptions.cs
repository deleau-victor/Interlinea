namespace Api.Currencies;

/// <summary>Where the exchange rates come from, and how often, from the <c>ExchangeRates</c> section.</summary>
internal sealed class ExchangeRatesOptions
{
    public const string Section = "ExchangeRates";

    /// <summary>The same euro rates at several addresses, tried in order: the first that answers wins.</summary>
    public IList<Uri> Sources { get; } = [];

    /// <summary>Age, counted from the fetch, past which the rates are fetched again.</summary>
    public TimeSpan MaxAge { get; set; }

    /// <summary>How often the age of the rates is checked.</summary>
    public TimeSpan CheckEvery { get; set; }

    public bool IsValid => Sources.Count > 0 && MaxAge > TimeSpan.Zero && CheckEvery > TimeSpan.Zero;
}
