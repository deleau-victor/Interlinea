namespace Domain.Common.Codes;

/// <summary>
/// IATA carrier code: 2 Uppercase letters (e.g. "AF", "PU", "U2").
/// </summary>
public readonly record struct CarrierCode
{
    private readonly string? _value;

    /// <summary>The code itself.</summary>
    /// <exception cref="InvalidOperationException">
    /// The code is <see langword="default"/>: its constructor, and so its validation, never ran.
    /// </exception>
    public string Value => _value ?? throw new InvalidOperationException("This CarrierCode was never initialized: it is a default value.");

    public CarrierCode(string value)
    {
        if (value is not { Length: 2 } || !value.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c)))
            throw new ArgumentException($"Invalid IATA carrier code: '{value}'.", nameof(value));
        _value = value;
    }

    public static implicit operator CarrierCode(string value) => new(value);
    public override string ToString() => Value;
}
