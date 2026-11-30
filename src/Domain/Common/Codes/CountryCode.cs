namespace Domain.Common.Codes;

/// <summary>
/// ISO 3166-1 alpha-2 country code: 2 Uppercase letters (e.g. "FR", "US", "JP").
/// </summary>
public readonly record struct CountryCode
{
    private readonly string? _value;

    /// <summary>The code itself.</summary>
    /// <exception cref="InvalidOperationException">
    /// The code is <see langword="default"/>: its constructor, and so its validation, never ran.
    /// </exception>
    public string Value => _value ?? throw new InvalidOperationException("This CountryCode was never initialized: it is a default value.");

    public CountryCode(string value)
    {
        if (value is not { Length: 2 } || !value.All(char.IsAsciiLetterUpper))
            throw new ArgumentException($"Invalid ISO country code: '{value}'.", nameof(value));
        _value = value;
    }

    public static implicit operator CountryCode(string value) => new(value);
    public override string ToString() => Value;
}
