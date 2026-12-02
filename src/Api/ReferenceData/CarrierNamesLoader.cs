using System.Globalization;
using Domain.Reference.Carriers;

namespace Api.ReferenceData;

/// <summary>
/// Builds the index of carrier names from the OpenTravelData airlines (<c>optd_airlines.csv</c>,
/// CC BY 4.0), fetched by <c>scripts/download-reference-data.sh</c>.
/// </summary>
/// <remarks>
/// Every name of a row counts: its name, its second name, and its alternate names, written
/// <c>en|LATAM Brasil|p=en|TAM Airlines|h</c> (a language, a name, flags glued to the next
/// language). A row without a two-letter code names no carrier a timetable can show: left out.
/// </remarks>
internal static partial class CarrierNamesLoader
{
    public const string ConfigurationKey = "ReferenceData:Airlines";
    public const string AliasesKey = "ReferenceData:CarrierAliases";

    private static readonly string[] Columns = ["2char_code", "name", "name2", "alt_names", "validity_from", "validity_to"];

    /// <param name="aliases">Names as Google writes them, to the code they mean: see <see cref="CarrierNames"/>.</param>
    /// <exception cref="FileNotFoundException">The file was never downloaded.</exception>
    /// <exception cref="InvalidDataException">The file lacks a column the index needs.</exception>
    public static CarrierNames Load(string path, IReadOnlyDictionary<string, string> aliases, ILogger logger)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException(
                $"No carrier data at {path}: run scripts/download-reference-data.sh, or set {ConfigurationKey}.", path);

        using IEnumerator<string> lines = File.ReadLines(path).GetEnumerator();
        if (!lines.MoveNext())
            throw new InvalidDataException($"{path} is empty.");
        string[] header = lines.Current.Split('^');
        string[] missing = [.. Columns.Where(name => !header.Contains(name))];
        if (missing.Length > 0)
            throw new InvalidDataException($"{path} lacks the column(s) {string.Join(", ", missing)}: not an OpenTravelData file?");
        Dictionary<string, int> column = Columns.ToDictionary(name => name, name => Array.IndexOf(header, name));

        var names = new List<CarrierName>();
        var refused = new List<string>();
        while (lines.MoveNext())
        {
            string[] row = lines.Current.Split('^');
            if (row.Length <= column.Values.Max())
            {
                refused.Add(row[0]);
                continue;
            }

            if (row[column["2char_code"]].Length == 0)
                continue;
            if (Read(row, column) is { } carrier)
                names.AddRange(carrier);
            else
                refused.Add(row[column["2char_code"]]);
        }

        CarrierNames index = new(names, aliases.Select(alias => new KeyValuePair<string, CarrierCode>(alias.Key, new CarrierCode(alias.Value))));
        LogLoaded(logger, names.Count, aliases.Count, path);
        if (refused.Count > 0)
            LogRefused(logger, refused.Count, string.Join(", ", refused));
        return index;
    }

    /// <summary>The names of one row, each over the row's period; <see langword="null"/> when the domain refuses it.</summary>
    private static List<CarrierName>? Read(string[] row, Dictionary<string, int> column)
    {
        try
        {
            var code = new CarrierCode(row[column["2char_code"]]);
            DateOnly? from = Day(row[column["validity_from"]]);
            DateOnly? to = Day(row[column["validity_to"]]);
            return [.. NamesOf(row, column)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(name => new CarrierName(name, code, from, to))];
        }
        catch (Exception refused) when (refused is ArgumentException or FormatException)
        {
            return null;
        }
    }

    private static IEnumerable<string> NamesOf(string[] row, Dictionary<string, int> column)
    {
        string[] alternates = row[column["alt_names"]].Split('|');
        return new[] { row[column["name"]], row[column["name2"]] }
            .Concat(alternates.Where((_, i) => i % 2 == 1))
            .Where(name => name.Trim().Length > 0);
    }

    private static DateOnly? Day(string text) =>
        text.Length == 0 ? null : DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} carrier names and {Aliases} aliases loaded from {Path}")]
    private static partial void LogLoaded(ILogger logger, int count, int aliases, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} carrier row(s) left out, refused by the domain: {Codes}")]
    private static partial void LogRefused(ILogger logger, int count, string codes);
}
