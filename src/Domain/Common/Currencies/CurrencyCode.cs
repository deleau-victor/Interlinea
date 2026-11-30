namespace Domain.Common.Currencies;

/// <summary>
/// ISO 4217 currency code: 3 uppercase letters (e.g. "EUR", "USD", "PEN").
/// </summary>
public readonly record struct CurrencyCode
{
    private readonly string? _value;

    /// <summary>The code itself.</summary>
    /// <exception cref="InvalidOperationException">
    /// The code is <see langword="default"/>: its constructor, and so its validation, never ran.
    /// </exception>
    public string Value => _value ?? throw new InvalidOperationException("This CurrencyCode was never initialized: it is a default value.");

    /// <exception cref="ArgumentException">The value is not three uppercase ASCII letters.</exception>
    public CurrencyCode(string value)
    {
        if (value is not { Length: 3 } || !value.All(char.IsAsciiLetterUpper))
            throw new ArgumentException($"Invalid ISO 4217 currency code: '{value}'.", nameof(value));
        _value = value;
    }

    public override string ToString() => Value;
}
