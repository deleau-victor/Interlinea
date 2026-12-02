using System.Globalization;
using System.Text;

namespace Domain.Reference.Carriers;

/// <summary>A name a carrier bore while it held a code: "Level" was LV until 2025-11-30, LL since.</summary>
/// <param name="ValidFrom">The first day the name went with this code; <see langword="null"/> when unknown.</param>
/// <param name="ValidTo">The last day; <see langword="null"/> while it still does.</param>
/// <exception cref="ArgumentException">The name is blank, or the period ends before it starts.</exception>
public sealed record CarrierName(string Name, CarrierCode Code, DateOnly? ValidFrom, DateOnly? ValidTo)
{
    public string Name { get; } = string.IsNullOrWhiteSpace(Name)
        ? throw new ArgumentException("A carrier name cannot be blank.", nameof(Name))
        : Name;

    public DateOnly? ValidTo { get; } = ValidTo < ValidFrom
        ? throw new ArgumentException("A name cannot stop going with a code before it started.", nameof(ValidTo))
        : ValidTo;

    public bool IsValidOn(DateOnly day) => (ValidFrom is null || day >= ValidFrom) && (ValidTo is null || day <= ValidTo);
}

/// <summary>
/// Finds the code of a carrier from the name a timetable gives it. Google names the carrier that
/// flies a segment ("Operated by Level") without its code, and a logo, like the identity of a
/// physical flight, needs the code.
/// </summary>
/// <remarks>
/// Exact names only, regardless of case and accents ("LATAM Perú" is "Latam Peru"). A near match
/// would pick one of ten LATAM subsidiaries: a wrong code is worse than none, which leaves the
/// selling carrier in place. Where a name is written otherwise than the reference data writes it
/// ("Latam Airlines Brasil" for "LATAM Brasil"), an alias says it, and wins.
/// </remarks>
public sealed class CarrierNames
{
    private readonly ILookup<string, CarrierName> _byName;
    private readonly Dictionary<string, CarrierCode> _aliases;

    /// <param name="names">Every name of every carrier, each over the period it held its code.</param>
    /// <param name="aliases">Names as timetables write them, to the code they mean.</param>
    public CarrierNames(IEnumerable<CarrierName> names, IEnumerable<KeyValuePair<string, CarrierCode>> aliases)
    {
        _byName = names.ToLookup(entry => Fold(entry.Name));
        _aliases = aliases.ToDictionary(alias => Fold(alias.Key), alias => alias.Value);
    }

    /// <summary>
    /// The code <paramref name="name"/> stood for on <paramref name="on"/>: an alias, or the one code
    /// the name went with that day. Two carriers bearing the name that day: not resolved.
    /// </summary>
    public bool TryResolve(string name, DateOnly on, out CarrierCode code)
    {
        string folded = Fold(name);
        if (_aliases.TryGetValue(folded, out code))
            return true;

        CarrierCode[] candidates = [.. _byName[folded].Where(entry => entry.IsValidOn(on)).Select(entry => entry.Code).Distinct()];
        code = candidates.Length == 1 ? candidates[0] : default;
        return candidates.Length == 1;
    }

    /// <summary>Upper case, without accents, trimmed: how two writings of one name compare.</summary>
    private static string Fold(string name)
    {
        var folded = new StringBuilder(name.Length);
        foreach (char c in name.Trim().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                folded.Append(char.ToUpperInvariant(c));
        }

        return folded.ToString();
    }
}
