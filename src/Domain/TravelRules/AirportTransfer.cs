namespace Domain.TravelRules;

/// <summary>Ground Transfer between two airports of the same city (Orly -> Roissy, Ezeiza -> Aeroparque).</summary>
/// <param name="From">The arrival airport of the first flight</param>
/// <param name="To">the departure airport of the next flight</param>
/// <param name="Duration">Estimated transfer time</param>
/// <param name="Cost">Estimated cost of the transfer</param>
/// <exception cref="ArgumentException">The transfer leads back to the airport it leaves from.</exception>
/// <exception cref="ArgumentOutOfRangeException">The duration is not positive.</exception>
public sealed record AirportTransfer(AirportCode From, AirportCode To, TimeSpan Duration, Money Cost)
{
    /// <summary>The arrival airport of the first flight.</summary>
    public AirportCode From { get; } = From;

    /// <summary>The departure airport of the next flight, never the one it leaves from.</summary>
    public AirportCode To { get; } = To != From
        ? To
        : throw new ArgumentException("A transfer leads to another airport than the one it leaves from.", nameof(To));

    /// <summary>Estimated transfer time, always positive.</summary>
    public TimeSpan Duration { get; } = Duration > TimeSpan.Zero
        ? Duration
        : throw new ArgumentOutOfRangeException(nameof(Duration), "A transfer takes some time.");
}
