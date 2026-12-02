using System.Text.Json;
using System.Text.Json.Nodes;
using Api.CircuitBreaker;
using Api.Contracts;
using Api.Jobs;
using Domain.Fares;
using Domain.Search.Planning;

namespace Api.IntegrationTests;

/// <summary>
/// The samples in <c>contracts/</c> are the worker's specification: the Python tests read the
/// same files. Each one must read back into its message whole, and convert into the domain.
/// </summary>
public sealed class ContractSamplesTests
{
    private static string Sample(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "contracts", name));

    private static T Read<T>(string name) => ContractJson.Deserialize<T>(Sample(name));

    [Fact]
    public void EverySample_IsReadByTheseTests()
    {
        // Arrange — a sample no test reads is a promise no one keeps.
        string[] known =
        [
            "claim.request.json", "claim.response.search.json", "claim.response.verify.json", "progress.request.json",
            "result.search.done.json", "result.search.empty.json", "result.verify.done.json",
            "result.failed.json", "result.degraded.json", "session.request.json",
        ];

        // Act
        IEnumerable<string> present = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "contracts"), "*.json").Select(Path.GetFileName)!;

        // Assert
        present.Should().BeEquivalentTo(known);
    }

    /// <summary>
    /// Read, then written again: the same document. An unknown or misspelt key is ignored on
    /// reading, so it only shows by its absence on the way back.
    /// </summary>
    [Theory]
    [InlineData("claim.request.json", typeof(ClaimRequest))]
    [InlineData("claim.response.search.json", typeof(ClaimedJobDto))]
    [InlineData("claim.response.verify.json", typeof(ClaimedJobDto))]
    [InlineData("progress.request.json", typeof(ProgressRequest))]
    [InlineData("result.search.done.json", typeof(ResultRequest))]
    [InlineData("result.search.empty.json", typeof(ResultRequest))]
    [InlineData("result.verify.done.json", typeof(ResultRequest))]
    [InlineData("result.failed.json", typeof(ResultRequest))]
    [InlineData("result.degraded.json", typeof(ResultRequest))]
    [InlineData("session.request.json", typeof(SessionRequest))]
    public void Sample_ReadAndWrittenAgain_IsTheSameDocument(string name, Type message)
    {
        // Arrange
        var sample = JsonNode.Parse(Sample(name));

        // Act
        object? read = JsonSerializer.Deserialize(Sample(name), message, ContractJson.Options);
        var written = JsonNode.Parse(JsonSerializer.Serialize(read, message, ContractJson.Options));

        // Assert
        JsonNode.DeepEquals(sample, written).Should().BeTrue($"{name} must hold exactly the members of {message.Name}, spelt alike; written back: {written}");
        written!["contract"]!.GetValue<int>().Should().Be(WorkerContract.Version);
    }

    [Fact]
    public void SearchClaim_HoldsAQueryTheDomainAccepts()
    {
        // Act
        ClaimedJobDto claimed = Read<ClaimedJobDto>("claim.response.search.json");
        PriceQuery query = claimed.Query!.ToDomain();

        // Assert
        claimed.Kind.Should().Be(JobKind.Search);
        query.Route.Should().Be(new Domain.Common.Route(new AirportCode("CDG"), new AirportCode("LIM")));
        query.Return.Should().Be(DateRange.Unique(new DateOnly(2027, 12, 20)));
    }

    [Fact]
    public void VerifyClaim_HoldsASightingTheDomainAccepts()
    {
        // Act
        ClaimedJobDto claimed = Read<ClaimedJobDto>("claim.response.verify.json");
        PriceSighting sighting = claimed.Sighting!.ToDomain(Flights.Airports);

        // Assert — the way out a results page showed, priced for the round trip: the panel finds the way back.
        claimed.Kind.Should().Be(JobKind.Verify);
        sighting.Price.Should().Be(new Money(834m, EUR));
        sighting.ReturnJourney.Should().BeNull();
        sighting.FirstJourney.DepartureAt.Should().Be(new DateTimeOffset(2027, 12, 1, 23, 25, 0, TimeSpan.FromHours(1)));
    }

    [Fact]
    public void VerifyClaim_HoldsTheQueryOfThePageItsPriceWasReadOn()
    {
        // Act
        PriceQuery query = Read<ClaimedJobDto>("claim.response.verify.json").Query!.ToDomain();

        // Assert — the way back's date, which the sighting alone does not say.
        query.Return.Should().Be(DateRange.Unique(new DateOnly(2027, 12, 20)));
    }

    [Fact]
    public void DoneSearch_HoldsSightingsTheDomainAccepts()
    {
        // Act
        ResultRequest result = Read<ResultRequest>("result.search.done.json");
        PriceSighting[] sightings = [.. result.Sightings!.Select(s => s.ToDomain(Flights.Airports))];

        // Assert — the direct flight, and the one through Madrid; each its way out alone.
        result.Status.Should().Be(ResultStatus.Done);
        sightings.Select(s => s.Price.Amount).Should().Equal(834m, 712m);
        sightings.Select(s => (s.Journeys.Count, s.FirstJourney.Segments.Count)).Should().Equal((1, 1), (1, 2));
        result.Sightings![1].Journeys[0].Segments[0].OperatedBy.Should().Be("Iberia Express");
    }

    [Fact]
    public void EmptySearch_SaysNoFlight_WithAnEmptyList()
    {
        // Act
        ResultRequest result = Read<ResultRequest>("result.search.empty.json");

        // Assert
        result.Status.Should().Be(ResultStatus.Done);
        result.Sightings.Should().NotBeNull().And.BeEmpty();
    }

    [Fact]
    public void DoneVerification_HoldsTicketsTheDomainAccepts()
    {
        // Act
        ResultRequest result = Read<ResultRequest>("result.verify.done.json");
        Ticket[] tickets = [.. result.Tickets!.Select(t => t.ToDomain(Guid.NewGuid(), Flights.Airports))];

        // Assert — the carrier's price with its link, an agency's without.
        tickets.Select(t => (t.Seller.Name, t.Seller.Kind, t.Price.Amount)).Should().Equal(
            ("Air France", SellerKind.Carrier, 834m), ("Opodo", SellerKind.Ota, 801.5m));
        tickets[1].BookingLink.Should().BeNull();
    }

    /// <remarks>The status travels by name: the enum is internal, a public test cannot take it.</remarks>
    [Theory]
    [InlineData("result.failed.json", nameof(ResultStatus.Failed))]
    [InlineData("result.degraded.json", nameof(ResultStatus.Degraded))]
    public void UnreadResult_SaysWhy_AndCarriesNoList(string name, string status)
    {
        // Act
        ResultRequest result = Read<ResultRequest>(name);

        // Assert
        result.Status.Should().Be(Enum.Parse<ResultStatus>(status));
        result.Reason.Should().NotBeNullOrWhiteSpace();
        result.Sightings.Should().BeNull();
        result.Tickets.Should().BeNull();
    }

    [Fact]
    public void Session_ReportsTheState()
    {
        // Act
        SessionRequest session = Read<SessionRequest>("session.request.json");

        // Assert
        session.State.Should().Be(WorkerSessionState.Expired);
    }
}
