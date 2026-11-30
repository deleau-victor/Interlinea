using System.Globalization;
using System.Text.Json;

namespace Api.Currencies;

/// <summary>The rates of one day, for one euro, as the source published them.</summary>
/// <param name="Count">How many currencies they cover.</param>
internal sealed record EuroRates(ExchangeRates Rates, DateOnly PublishedOn, int Count);

/// <summary>
/// Reads the euro table of exchange-api (fawazahmed0, CC0):
/// <c>{ "date": "2026-11-30", "eur": { "usd": 1.0916, "pen": 3.8047, "1inch": 19.79, … } }</c>.
/// </summary>
/// <remarks>
/// The table mixes currencies and crypto tokens. A currency code is three letters; a token
/// with three letters (btc) passes too, harmless: no search is priced in it. A rate that is not
/// a positive number is left out, the rest of the day's rates kept.
/// </remarks>
internal static class EuroRatesReader
{
    private static readonly CurrencyCode Euro = new("EUR");

    /// <exception cref="InvalidDataException">
    /// Not a euro table, or not a single rate in it: whatever it is, it must not replace good rates.
    /// </exception>
    public static EuroRates Read(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("date", out JsonElement date)
                || !root.TryGetProperty("eur", out JsonElement table) || table.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Not a euro rates table: a date and an \"eur\" object are expected.");

            List<(CurrencyCode From, CurrencyCode To, decimal Rate)> rates = [.. table.EnumerateObject()
                .Where(entry => IsCurrencyCode(entry.Name) && entry.Name != "eur")
                .Select(entry => (Code: entry.Name, Rate: PositiveRate(entry.Value)))
                .Where(entry => entry.Rate is not null)
                .Select(entry => (Euro, new CurrencyCode(entry.Code.ToUpperInvariant()), entry.Rate!.Value))];
            if (rates.Count == 0)
                throw new InvalidDataException("The euro table holds no rate.");

            return new EuroRates(
                new ExchangeRates(rates),
                DateOnly.ParseExact(date.GetString() ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture),
                rates.Count);
        }
        catch (Exception malformed) when (malformed is JsonException or FormatException or InvalidOperationException)
        {
            throw new InvalidDataException($"Unreadable euro rates table: {malformed.Message}", malformed);
        }
    }

    private static bool IsCurrencyCode(string name) => name.Length == 3 && name.All(char.IsAsciiLetterLower);

    private static decimal? PositiveRate(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out decimal rate) && rate > 0m ? rate : null;
}
