namespace Api.Contracts;

internal sealed record MoneyDto(decimal Amount, string Currency)
{
    public Money ToDomain() => new(Amount, new CurrencyCode(ContractJson.Required(Currency, nameof(Currency))));

    public static MoneyDto Of(Money money) => new(money.Amount, money.Currency.Value);
}
