using Api.ReferenceData;
using Domain.Reference.Airports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Api.IntegrationTests.ReferenceData;

/// <summary>
/// Against <c>optd_sample.csv</c>: real OpenTravelData rows, whole, with every column. Paris
/// (CDG, ORY and the city PAR), Madrid, Lima as an airport and as a city, Amman-Marka (two cities),
/// a heliport, a city-and-airport, two codes reused after a closure (AAP, OTO, the closed row
/// first), and two rows made up for the test: El Dorado with its time zone replaced by one that
/// does not exist, and Charles de Gaulle repeated at the end under another name.
/// </summary>
public sealed class AirportCatalogLoaderTests
{
    private static readonly string Sample = Path.Combine(AppContext.BaseDirectory, "ReferenceData", "optd_sample.csv");

    /// <summary>Keeps what the loader logs: the logger is the only port it has.</summary>
    private sealed class RecordingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    private static AirportCatalog Load(RecordingLogger? logger = null) => AirportCatalogLoader.Load(Sample, logger ?? new RecordingLogger());

    private static AirportCode Code(string code) => new(code);

    [Fact]
    public void Load_TheTwoParisAirports_ServeTheSameCity()
    {
        // Act
        AirportCatalog airports = Load();

        // Assert
        airports.SameCity(Code("CDG"), Code("ORY")).Should().BeTrue();
        airports.Get(Code("CDG")).CityCode.Should().Be(new CityCode("PAR"));
        airports.Get(Code("ORY")).Name.Should().Be("Paris Orly Airport");
    }

    [Fact]
    public void Load_AnAirportListedAgainAsACity_IsLoadedOnce_WithItsOwnTimeZone()
    {
        // Act — Lima is a city row and an airport row under the same code.
        AirportCatalog airports = Load();

        // Assert — December in Lima: −05:00, no summer time.
        Airport lima = airports.Get(Code("LIM"));
        lima.Name.Should().Be("Jorge Chávez International Airport");
        lima.Country.Should().Be(new CountryCode("PE"));
        lima.At(new DateOnly(2026, 12, 1), new TimeOnly(10, 0)).Offset.Should().Be(TimeSpan.FromHours(-5));
        lima.Coords.Latitude.Should().BeApproximately(-12.02, 0.01);
        lima.Coords.Longitude.Should().BeApproximately(-77.11, 0.01);
    }

    [Fact]
    public void Load_KeepsAirports_AndNothingElse()
    {
        // Act
        AirportCatalog airports = Load();

        // Assert — a city alone, a heliport: not airports. A city that is also an airport: one.
        airports.Contains(Code("PAR")).Should().BeFalse();
        airports.Contains(Code("AGM")).Should().BeFalse();
        airports.Contains(Code("AAS")).Should().BeTrue();
    }

    [Fact]
    public void Load_ACodeReusedAfterAClosure_IsTheAirportInService()
    {
        // Act — the closed airport comes first in the file, for both codes.
        AirportCatalog airports = Load();

        // Assert
        airports.Get(Code("OTO")).Name.Should().Be("Otog Banner Wulan Airport");
        airports.Get(Code("AAP")).Name.Should().Be("APT Pranoto Airport");
    }

    [Fact]
    public void Load_AnAirportOfSeveralCities_BelongsToTheFirst()
    {
        // Act — Amman-Marka lists AMM, then ADJ.
        AirportCatalog airports = Load();

        // Assert
        airports.Get(Code("ADJ")).CityCode.Should().Be(new CityCode("AMM"));
    }

    [Fact]
    public void Load_ARowTheDomainRefuses_IsLeftOut_AndTheOthersLoad()
    {
        // Act — El Dorado's time zone exists on no host.
        AirportCatalog airports = Load();

        // Assert
        airports.Contains(Code("BOG")).Should().BeFalse();
        airports.Contains(Code("LIM")).Should().BeTrue();
    }

    [Fact]
    public void Load_ACodeInServiceTwice_KeepsTheFirstRow()
    {
        // Act — Charles de Gaulle again, at the end of the file.
        AirportCatalog airports = Load();

        // Assert
        airports.Get(Code("CDG")).Name.Should().Be("Paris Charles de Gaulle Airport");
    }

    [Fact]
    public void Load_TheRowsLeftOut_AreLoggedOnce_ByTheirCodes()
    {
        // Arrange
        var logger = new RecordingLogger();

        // Act
        Load(logger);

        // Assert — the refused time zone and the repeated code, in the order of the file.
        logger.Entries.Should().ContainSingle(entry => entry.Level == LogLevel.Warning)
            .Which.Message.Should().StartWith("2 airport row(s) left out").And.EndWith(": BOG, CDG");
    }

    [Fact]
    public void Load_TellsHowManyAirportsItLoaded()
    {
        // Arrange
        var logger = new RecordingLogger();

        // Act
        Load(logger);

        // Assert — AAP, AAS, ADJ, CDG, LIM, MAD, ORY, OTO.
        logger.Entries.Should().ContainSingle(entry => entry.Level == LogLevel.Information)
            .Which.Message.Should().Contain("8 airports");
    }

    [Fact]
    public void Load_WithoutTheFile_SaysHowToGetIt()
    {
        // Arrange
        string missing = Path.Combine(AppContext.BaseDirectory, "ReferenceData", "absent.csv");

        // Act
        Func<AirportCatalog> load = () => AirportCatalogLoader.Load(missing, new RecordingLogger());

        // Assert
        load.Should().ThrowExactly<FileNotFoundException>().WithMessage("*scripts/download-reference-data.sh*");
    }

    [Fact]
    public void Load_WithAColumnMissing_IsRefusedWhole()
    {
        // Arrange — the sample without its time zone column.
        string withoutTimeZones = Path.Combine(Path.GetTempPath(), $"optd_{Guid.NewGuid():N}.csv");
        string[] lines = File.ReadAllLines(Sample);
        int timezone = Array.IndexOf(lines[0].Split('^'), "timezone");
        File.WriteAllLines(withoutTimeZones, lines.Select(line => string.Join('^', line.Split('^').Where((_, i) => i != timezone))));

        try
        {
            // Act
            Func<AirportCatalog> load = () => AirportCatalogLoader.Load(withoutTimeZones, new RecordingLogger());

            // Assert
            load.Should().ThrowExactly<InvalidDataException>().WithMessage("*timezone*");
        }
        finally
        {
            File.Delete(withoutTimeZones);
        }
    }

    [Fact]
    public async Task TheApi_ServesTheCatalogOfItsConfiguration()
    {
        // Arrange — the test Api is configured on the sample.
        ApiFactory api = await ApiFactory.GetAsync();

        // Act
        AirportCatalog airports = api.Services.GetRequiredService<AirportCatalog>();

        // Assert — the sample, not the downloaded file: El Dorado is refused in the sample only.
        airports.SameCity(Code("CDG"), Code("ORY")).Should().BeTrue();
        airports.Contains(Code("BOG")).Should().BeFalse();
    }

    [Fact]
    public async Task TheApi_WithoutItsAirportFile_DoesNotStart()
    {
        // Arrange — an Api pointed at a file that was never downloaded.
        await using ApiFactory api = (await ApiFactory.GetAsync()).WithOwnDatabase(new Dictionary<string, string>
        {
            [AirportCatalogLoader.ConfigurationKey] = Path.Combine(AppContext.BaseDirectory, "ReferenceData", "absent.csv"),
        });

        // Act — the start, not a first request, must fail.
        Func<IServiceProvider> start = () => api.Services;

        // Assert
        start.Should().Throw<FileNotFoundException>();
    }
}
