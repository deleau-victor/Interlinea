using System.Globalization;
using Domain.Reference.Airports;

namespace Api.ReferenceData;

/// <summary>
/// Builds the airport catalog from the OpenTravelData points of reference
/// (<c>optd_por_public.csv</c>, CC BY 4.0), fetched by <c>scripts/download-reference-data.sh</c>.
/// </summary>
/// <remarks>
/// The file lists every point of reference: cities, rail stations, heliports, airports, some
/// closed for decades and their code since given to another. An airport is a row whose
/// location type holds <c>A</c> (<c>A</c>, or <c>CA</c> for a city that is its own airport) and
/// that has no end date. Columns are found by name, so that a column added upstream breaks nothing.
/// </remarks>
internal static partial class AirportCatalogLoader
{
    public const string ConfigurationKey = "ReferenceData:Airports";

    private static readonly string[] Columns =
        ["iata_code", "name", "latitude", "longitude", "date_until", "country_code", "timezone", "city_code_list", "location_type"];

    /// <summary>
    /// The airports in service. A row the domain refuses (an unknown time zone on this host, a
    /// malformed code) is left out and logged, rather than stopping the Api for one airport.
    /// </summary>
    /// <exception cref="FileNotFoundException">The file was never downloaded.</exception>
    /// <exception cref="InvalidDataException">The file lacks a column the catalog needs: it is not what we read.</exception>
    public static AirportCatalog Load(string path, ILogger logger)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException(
                $"No airport data at {path}: run scripts/download-reference-data.sh, or set {ConfigurationKey}.", path);

        using IEnumerator<string> lines = File.ReadLines(path).GetEnumerator();
        if (!lines.MoveNext())
            throw new InvalidDataException($"{path} is empty.");
        Dictionary<string, int> column = IndexOf(lines.Current.Split('^'), path);

        var airports = new Dictionary<AirportCode, Airport>();
        var refused = new List<string>();
        while (lines.MoveNext())
        {
            string[] row = lines.Current.Split('^');
            if (row.Length <= column.Values.Max())
            {
                refused.Add(row[0]);
                continue;
            }

            if (!row[column["location_type"]].Contains('A', StringComparison.Ordinal) || row[column["date_until"]].Length > 0)
                continue;

            if (Read(row, column) is { } airport && airports.TryAdd(airport.Code, airport))
                continue;
            refused.Add(row[column["iata_code"]]);
        }

        LogLoaded(logger, airports.Count, path);
        if (refused.Count > 0)
            LogRefused(logger, refused.Count, string.Join(", ", refused));

        return new AirportCatalog(airports.Values);
    }

    private static Dictionary<string, int> IndexOf(string[] header, string path)
    {
        string[] missing = [.. Columns.Where(name => !header.Contains(name))];
        return missing.Length == 0
            ? Columns.ToDictionary(name => name, name => Array.IndexOf(header, name))
            : throw new InvalidDataException($"{path} lacks the column(s) {string.Join(", ", missing)}: not an OpenTravelData file?");
    }

    /// <summary>The airport of a row, or <see langword="null"/> when the domain refuses it.</summary>
    private static Airport? Read(string[] row, Dictionary<string, int> column)
    {
        try
        {
            return new Airport(
                new AirportCode(row[column["iata_code"]]),
                row[column["name"]],
                new CityCode(row[column["city_code_list"]].Split(',')[0]),
                new CountryCode(row[column["country_code"]]),
                row[column["timezone"]],
                new GeoPoint(
                    double.Parse(row[column["latitude"]], CultureInfo.InvariantCulture),
                    double.Parse(row[column["longitude"]], CultureInfo.InvariantCulture)));
        }
        catch (Exception refused) when (refused is ArgumentException or FormatException
            or TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} airports loaded from {Path}")]
    private static partial void LogLoaded(ILogger logger, int count, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} airport row(s) left out, refused by the domain or a duplicate code: {Codes}")]
    private static partial void LogRefused(ILogger logger, int count, string codes);
}
