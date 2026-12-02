using Domain.Reference.Carriers;

namespace Domain.UnitTests.Reference.Carriers;

public sealed class CarrierNamesTests
{
    private static readonly DateOnly December2026 = new(2026, 12, 1);

    private static CarrierName Named(string name, string code, string? from = null, string? to = null) =>
        new(name, new CarrierCode(code), from is null ? null : DateOnly.Parse(from, CultureInfo.InvariantCulture),
            to is null ? null : DateOnly.Parse(to, CultureInfo.InvariantCulture));

    /// <summary>Real rows of OpenTravelData: Level changed code on 2025-12-01; two carriers are called Iberojet.</summary>
    private static readonly CarrierNames Names = new(
        [
            Named("Iberia Express", "I2", "2012-03-25"),
            Named("Level", "LV", "2017-06-01", "2025-11-30"),
            Named("Level", "LL", "2025-12-01"),
            Named("LATAM Perú", "LP", "1998-01-01"),
            Named("LAN Perú", "LP", "1998-01-01"),
            Named("Iberojet", "E9"),
            Named("Iberojet", "6O"),
        ],
        [new KeyValuePair<string, CarrierCode>("Latam Airlines Brasil", new CarrierCode("JJ"))]);

    /// <remarks>The null is typed: CarrierCode converts from string implicitly, and would take it for one.</remarks>
    private static CarrierCode? Resolved(string name, DateOnly on) =>
        Names.TryResolve(name, on, out CarrierCode code) ? code : (CarrierCode?)null;

    [Fact]
    public void TryResolve_AnExactName_GivesItsCode()
    {
        Resolved("Iberia Express", December2026).Should().Be(new CarrierCode("I2"));
    }

    [Theory]
    [InlineData("IBERIA EXPRESS")]
    [InlineData("iberia express")]
    [InlineData("  Iberia Express ")]
    public void TryResolve_IgnoresCaseAndSurroundingSpaces(string name)
    {
        Resolved(name, December2026).Should().Be(new CarrierCode("I2"));
    }

    [Fact]
    public void TryResolve_IgnoresAccents()
    {
        // The reference data writes "LATAM Perú"; a timetable may not.
        Resolved("Latam Peru", December2026).Should().Be(new CarrierCode("LP"));
    }

    [Fact]
    public void TryResolve_AnotherNameOfTheSameCarrier_GivesTheSameCode()
    {
        Resolved("LAN Perú", December2026).Should().Be(new CarrierCode("LP"));
    }

    [Theory]
    [InlineData("2024-06-01", "LV")]
    [InlineData("2025-11-30", "LV")]
    [InlineData("2025-12-01", "LL")]
    [InlineData("2026-12-01", "LL")]
    public void TryResolve_TakesTheCodeTheNameWentWithOnTheDayOfTheFlight(string day, string code)
    {
        // A flight operated by Level in December 2026 is LL's, not the old LV's.
        Resolved("Level", DateOnly.Parse(day, CultureInfo.InvariantCulture)).Should().Be(new CarrierCode(code));
    }

    [Fact]
    public void TryResolve_BeforeAnyPeriodOfTheName_IsNotResolved()
    {
        Resolved("Level", new DateOnly(2010, 1, 1)).Should().BeNull();
    }

    [Fact]
    public void TryResolve_ANameTwoCarriersBearTheSameDay_IsNotResolved()
    {
        // Picking one would put the wrong logo on the plane: no code is better.
        Resolved("Iberojet", December2026).Should().BeNull();
    }

    [Fact]
    public void TryResolve_AnUnknownName_IsNotResolved()
    {
        Resolved("Unknown Air", December2026).Should().BeNull();
    }

    [Fact]
    public void TryResolve_APartOfAName_IsNotResolved()
    {
        // "LATAM" names ten subsidiaries: no near match.
        Resolved("Latam", December2026).Should().BeNull();
    }

    [Fact]
    public void TryResolve_AnAlias_GivesItsCode_WhateverItsCase()
    {
        // Google writes "Latam Airlines Brasil" what the reference data calls "LATAM Brasil".
        Resolved("LATAM AIRLINES BRASIL", December2026).Should().Be(new CarrierCode("JJ"));
    }

    [Fact]
    public void TryResolve_AnAlias_WinsOverTheReferenceData()
    {
        // An alias is a decision someone wrote down: it is not second-guessed by the table.
        var names = new CarrierNames([Named("Level", "LL", "2025-12-01")], [new KeyValuePair<string, CarrierCode>("Level", new CarrierCode("IB"))]);

        names.TryResolve("Level", December2026, out CarrierCode code).Should().BeTrue();
        code.Should().Be(new CarrierCode("IB"));
    }

    [Fact]
    public void CarrierName_Blank_IsRefused()
    {
        Func<CarrierName> name = () => Named(" ", "LL");

        name.Should().ThrowExactly<ArgumentException>();
    }

    [Fact]
    public void CarrierName_EndingBeforeItStarts_IsRefused()
    {
        Func<CarrierName> name = () => Named("Level", "LL", "2025-12-01", "2025-11-30");

        name.Should().ThrowExactly<ArgumentException>();
    }

    [Fact]
    public void CarrierName_ValidOnItsFirstAndLastDays()
    {
        CarrierName level = Named("Level", "LV", "2017-06-01", "2025-11-30");

        (level.IsValidOn(new DateOnly(2017, 6, 1)), level.IsValidOn(new DateOnly(2025, 11, 30))).Should().Be((true, true));
    }
}
