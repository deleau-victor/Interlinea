namespace Domain.Common.Codes;

/// <summary>
/// IATA city code: 3 Uppercase letters (e.g. "PAR", "MAD", "BRU").
/// A IATA city code contains many airports e.g. PAR = CDG + ORY
/// </summary>
public readonly record struct CityCode
{
    private readonly string? _value;

    /// <summary>The code itself.</summary>
    /// <exception cref="InvalidOperationException">
    /// The code is <see langword="default"/>: its constructor, and so its validation, never ran.
    /// </exception>
    public string Value => _value ?? throw new InvalidOperationException("This CityCode was never initialized: it is a default value.");

    public CityCode(string value)
    {
        if (value is not { Length: 3 } || !value.All(char.IsAsciiLetterUpper))
            throw new ArgumentException($"Invalid IATA city code: '{value}'.", nameof(value));
        _value = value;
    }

    public static implicit operator CityCode(string value) => new(value);
    public override string ToString() => Value;
}
