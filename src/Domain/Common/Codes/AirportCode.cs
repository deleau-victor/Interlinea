namespace Domain.Common.Codes;

/// <summary>
/// IATA airport code: 3 Uppercase letters (e.g. "CDG", "JFK", "LAX").
/// </summary>
public readonly record struct AirportCode
{
    private readonly string? _value;

    /// <summary>The code itself.</summary>
    /// <exception cref="InvalidOperationException">
    /// The code is <see langword="default"/>: its constructor, and so its validation, never ran.
    /// </exception>
    public string Value => _value ?? throw new InvalidOperationException("This AirportCode was never initialized: it is a default value.");

    public AirportCode(string value)
    {
        if (value is not { Length: 3 } || !value.All(char.IsAsciiLetterUpper))
            throw new ArgumentException($"Invalid IATA airport code: '{value}'.", nameof(value));
        _value = value;
    }

    public static implicit operator AirportCode(string value) => new(value);
    public override string ToString() => Value;
}
