namespace Tests.Common.Builders;

/// <summary>The currencies the tests use, so that a price reads <c>new Money(80m, EUR)</c>.</summary>
public static class CurrencyCodes
{
    public static readonly CurrencyCode EUR = new("EUR");
    public static readonly CurrencyCode USD = new("USD");
    public static readonly CurrencyCode GBP = new("GBP");
}
