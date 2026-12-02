using Api.ReferenceData;
using Domain.Reference.Carriers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Api.IntegrationTests.ReferenceData;

/// <summary>
/// Against <c>optd_airlines_sample.csv</c>: real OpenTravelData rows, whole. Level under its three
/// periods (LV, LL, and a 2020 LL of Level Europe), KLM, TUI Airways and its second name, LATAM Brasil and
/// LATAM Perú with their alternate names, the two Iberojets, a row without a two-letter code, and
/// one row made up for the test whose period ends before it starts.
/// </summary>
public sealed class CarrierNamesLoaderTests
{
    private static readonly string Sample = Path.Combine(AppContext.BaseDirectory, "ReferenceData", "optd_airlines_sample.csv");
    private static readonly DateOnly December2026 = new(2026, 12, 1);

    private sealed class RecordingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    private static CarrierNames Load(RecordingLogger? logger = null, Dictionary<string, string>? aliases = null) =>
        CarrierNamesLoader.Load(Sample, aliases ?? [], logger ?? new RecordingLogger());

    private static string? Resolved(CarrierNames names, string name, DateOnly on) =>
        names.TryResolve(name, on, out CarrierCode code) ? code.Value : null;

    [Fact]
    public void Load_TheMainName_GivesTheCode()
    {
        Resolved(Load(), "Iberia Express", December2026).Should().Be("I2");
    }

    [Fact]
    public void Load_TheSecondName_GivesTheCodeToo()
    {
        // "Britannia Airways" is TUI Airways' second name, and none of its alternate names, accents
        // and case aside.
        Resolved(Load(), "Britannia Airways", December2026).Should().Be("BY");
    }

    [Fact]
    public void Load_TheAlternateNames_GiveTheCodeToo()
    {
        // "en|LATAM Brasil|p=en|TAM Airlines|h=en|TAM Linhas Aereas|h": every other token is a name.
        CarrierNames names = Load();

        (Resolved(names, "TAM Airlines", December2026), Resolved(names, "TAM Linhas Aereas", December2026)).Should().Be(("JJ", "JJ"));
        Resolved(names, "p=en", December2026).Should().BeNull();
    }

    [Theory]
    [InlineData("2024-06-01", "LV")]
    [InlineData("2026-12-01", "LL")]
    public void Load_KeepsEachPeriodOfAName(string day, string code)
    {
        Resolved(Load(), "Level", DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture)).Should().Be(code);
    }

    [Fact]
    public void Load_TwoCarriersBearingTheSameName_ResolveToNeither()
    {
        Resolved(Load(), "Iberojet", December2026).Should().BeNull();
    }

    [Fact]
    public void Load_ARowWithoutATwoLetterCode_NamesNoCarrier()
    {
        Resolved(Load(), "AIS Airlines", December2026).Should().BeNull();
    }

    [Fact]
    public void Load_AnAlias_ResolvesWhatTheReferenceDataWritesOtherwise()
    {
        CarrierNames names = Load(aliases: new() { ["Latam Airlines Brasil"] = "JJ" });

        Resolved(names, "Latam Airlines Brasil", December2026).Should().Be("JJ");
    }

    [Fact]
    public void Load_ARowTheDomainRefuses_IsLeftOut_AndLogged()
    {
        // Arrange
        var logger = new RecordingLogger();

        // Act
        CarrierNames names = Load(logger);

        // Assert
        Resolved(names, "Made Up Air", December2026).Should().BeNull();
        logger.Entries.Should().ContainSingle(entry => entry.Level == LogLevel.Warning)
            .Which.Message.Should().StartWith("1 carrier row(s) left out").And.EndWith(": ZZ");
    }

    [Fact]
    public void Load_WithoutTheFile_SaysHowToGetIt()
    {
        // Act
        Func<CarrierNames> load = () => CarrierNamesLoader.Load(Path.Combine(AppContext.BaseDirectory, "absent.csv"), new Dictionary<string, string>(), new RecordingLogger());

        // Assert
        load.Should().ThrowExactly<FileNotFoundException>().WithMessage("*scripts/download-reference-data.sh*");
    }

    [Fact]
    public void Load_WithAColumnMissing_IsRefusedWhole()
    {
        // Arrange — the sample without its validity column.
        string withoutValidity = Path.Combine(Path.GetTempPath(), $"optd_{Guid.NewGuid():N}.csv");
        string[] lines = File.ReadAllLines(Sample);
        int validity = Array.IndexOf(lines[0].Split('^'), "validity_to");
        File.WriteAllLines(withoutValidity, lines.Select(line => string.Join('^', line.Split('^').Where((_, i) => i != validity))));

        try
        {
            // Act
            Func<CarrierNames> load = () => CarrierNamesLoader.Load(withoutValidity, new Dictionary<string, string>(), new RecordingLogger());

            // Assert
            load.Should().ThrowExactly<InvalidDataException>().WithMessage("*validity_to*");
        }
        finally
        {
            File.Delete(withoutValidity);
        }
    }

    [Fact]
    public async Task TheApi_ServesTheNamesOfItsConfiguration_WithItsAliases()
    {
        // Arrange — the test Api reads the sample, and the aliases of appsettings.json.
        ApiFactory api = await ApiFactory.GetAsync();

        // Act
        CarrierNames names = api.Services.GetRequiredService<CarrierNames>();

        // Assert
        (Resolved(names, "Level", December2026), Resolved(names, "Latam Airlines Brasil", December2026)).Should().Be(("LL", "JJ"));
    }

    [Fact]
    public async Task TheApi_WithoutItsCarrierFile_DoesNotStart()
    {
        // Arrange
        await using ApiFactory api = (await ApiFactory.GetAsync()).WithOwnDatabase(new Dictionary<string, string>
        {
            [CarrierNamesLoader.ConfigurationKey] = Path.Combine(AppContext.BaseDirectory, "ReferenceData", "absent.csv"),
        });

        // Act
        Func<IServiceProvider> start = () => api.Services;

        // Assert
        start.Should().Throw<FileNotFoundException>();
    }
}
