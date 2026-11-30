using Api.CircuitBreaker;
using Api.Searches;

namespace Api.IntegrationTests.Pauses;

/// <summary>A pure function: no base, no container.</summary>
public sealed class EstimationTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static TimeSpan Seconds(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public void CompletionAt_IsEveryJobLeft_AtItsMeasuredCost()
    {
        // Act — 10 jobs ahead and 20 of its own, all reading results pages, at 6 seconds each.
        DateTimeOffset? at = Estimation.CompletionAt(Now, new JobsLeft(Search: 30, Verify: 0), new JobDurations(Seconds(6), Seconds(6)), halt: null);

        // Assert
        at.Should().Be(Now + Seconds(180));
    }

    [Fact]
    public void CompletionAt_PricesEachKindAtItsOwnCost()
    {
        // Act — 3 results pages at 10 s, 30 booking panels at 4 s: 150 s. Swapped, 312 s.
        DateTimeOffset? at = Estimation.CompletionAt(Now, new JobsLeft(Search: 3, Verify: 30), new JobDurations(Seconds(10), Seconds(4)), halt: null);

        // Assert
        at.Should().Be(Now + Seconds(150));
    }

    [Fact]
    public void CompletionAt_AKindNeverMeasured_CostsWhatTheOtherCosts()
    {
        // Act — no panel read yet: its cost is taken from the pages.
        DateTimeOffset? at = Estimation.CompletionAt(Now, new JobsLeft(Search: 1, Verify: 30), new JobDurations(Seconds(6), Verify: null), halt: null);

        // Assert
        at.Should().Be(Now + Seconds(186));
    }

    [Fact]
    public void CompletionAt_NoPageMeasured_CostsWhatAPanelCosts()
    {
        // Act — the latest pages were all abandoned, panels were read: 5 jobs at 4 s.
        DateTimeOffset? at = Estimation.CompletionAt(Now, new JobsLeft(Search: 2, Verify: 3), new JobDurations(Search: null, Seconds(4)), halt: null);

        // Assert
        at.Should().Be(Now + Seconds(20));
    }

    [Fact]
    public void CompletionAt_WithNothingMeasured_IsUnknown()
    {
        // Act
        DateTimeOffset? at = Estimation.CompletionAt(Now, new JobsLeft(Search: 3, Verify: 30), new JobDurations(null, null), halt: null);

        // Assert
        at.Should().BeNull();
    }

    [Fact]
    public void CompletionAt_DuringABreak_StartsWhenTheBreakerReopens()
    {
        // Act — the breaker reopens in an hour.
        DateTimeOffset? at = Estimation.CompletionAt(Now, new JobsLeft(Search: 30, Verify: 0), new JobDurations(Seconds(6), Seconds(6)),
            new Halt(Halt.Degraded, Now.AddHours(1)));

        // Assert
        at.Should().Be(Now.AddHours(1) + Seconds(180));
    }

    [Fact]
    public void CompletionAt_WhileTheSessionIsDead_IsUnknown()
    {
        // Act — nothing resumes before a new profile is provided, by hand.
        DateTimeOffset? at = Estimation.CompletionAt(Now, new JobsLeft(Search: 30, Verify: 0), new JobDurations(Seconds(6), Seconds(6)),
            new Halt(Halt.SessionExpired, ResumesAt: null));

        // Assert
        at.Should().BeNull();
    }

    [Fact]
    public void CompletionAt_WithNothingLeft_IsNow()
    {
        // Act — every job done, the last step being the ranking itself.
        DateTimeOffset? at = Estimation.CompletionAt(Now, new JobsLeft(0, 0), new JobDurations(Seconds(6), Seconds(6)), halt: null);

        // Assert
        at.Should().Be(Now);
    }
}
