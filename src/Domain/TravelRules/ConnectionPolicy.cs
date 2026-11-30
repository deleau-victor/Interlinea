namespace Domain.TravelRules;

/// <summary>
/// The rules of a self transfer
/// </summary>
public sealed record ConnectionPolicy
{
    /// <param name="selfTransferCabinOnly">Minimum time between two tickets with carry-on baggage only.</param>
    /// <param name="selfTransferCheckedBag">Minimum time between two tickets with a checked bag to recheck.</param>
    /// <param name="maxLayover">Maximum time between two tickets.</param>
    /// <param name="overnightThreshold">Minimum wait for a hotel night to be counted.</param>
    /// <param name="nightStart">Local time the night starts at.</param>
    /// <param name="nightEnd">Local time the night ends at.</param>
    /// <param name="estimatedHotelNight">Estimated cost of a night at a hotel.</param>
    /// <param name="estimatedCheckedBag">Estimated cost of a checked bag bought as an option.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The cabin-only margin is not positive, the checked-bag margin is shorter than it, the
    /// maximum layover is shorter than the checked-bag margin, or the overnight threshold is not
    /// positive or exceeds the maximum layover.
    /// </exception>
    /// <exception cref="ArgumentException">The night starts when it ends: it would be held by every wait.</exception>
    public ConnectionPolicy(
        TimeSpan selfTransferCabinOnly,
        TimeSpan selfTransferCheckedBag,
        TimeSpan maxLayover,
        TimeSpan overnightThreshold,
        TimeOnly nightStart,
        TimeOnly nightEnd,
        Money estimatedHotelNight,
        Money estimatedCheckedBag)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(selfTransferCabinOnly, TimeSpan.Zero);
        // A bag to recheck never takes less time than none.
        ArgumentOutOfRangeException.ThrowIfLessThan(selfTransferCheckedBag, selfTransferCabinOnly);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLayover, selfTransferCheckedBag);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(overnightThreshold, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(overnightThreshold, maxLayover);
        if (nightStart == nightEnd)
            throw new ArgumentException("The night must last: an empty one is held by every wait.", nameof(nightEnd));

        SelfTransferCabinOnly = selfTransferCabinOnly;
        SelfTransferCheckedBag = selfTransferCheckedBag;
        MaxLayover = maxLayover;
        OvernightThreshold = overnightThreshold;
        NightStart = nightStart;
        NightEnd = nightEnd;
        EstimatedHotelNight = estimatedHotelNight;
        EstimatedCheckedBag = estimatedCheckedBag;
    }

    /// <summary>Minimum time between two flights when traveling with carry-on baggage only</summary>
    public TimeSpan SelfTransferCabinOnly { get; }

    /// <summary>Minimum time between two flights when traveling with checked baggages</summary>
    public TimeSpan SelfTransferCheckedBag { get; }

    /// <summary>Maximum allowed time between two tickets</summary>
    public TimeSpan MaxLayover { get; }

    /// <summary>
    /// Minimum wait for a hotel night to be counted. Not enough on its own: the wait must also
    /// span the night, see <see cref="SpendsTheNight"/>.
    /// </summary>
    public TimeSpan OvernightThreshold { get; }

    /// <summary>Local time the night starts at, wherever the traveller waits.</summary>
    public TimeOnly NightStart { get; }

    /// <summary>
    /// Local time the night ends at. Earlier than <see cref="NightStart"/> when the night
    /// crosses midnight: 23:00 to 05:00.
    /// </summary>
    public TimeOnly NightEnd { get; }

    /// <summary>Estimated cost of a night at a hotel</summary>
    public Money EstimatedHotelNight { get; }

    /// <summary>
    /// Estimated cost of a checked bag bought as an option, counted once per ticket whose fare
    /// does not include one, a round trip included.
    /// </summary>
    public Money EstimatedCheckedBag { get; }

    /// <summary>A margin specific to an airport and a type of baggage, it replaces the general margin</summary>
    /// <remarks>Copied when set; each margin is positive and no longer than <see cref="MaxLayover"/>.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">A margin is not positive or exceeds the maximum layover.</exception>
    public IReadOnlyDictionary<(AirportCode Airport, BaggageOption Baggage), TimeSpan> AirportOverrides
    {
        get;
        init => field = value.Values.All(margin => margin > TimeSpan.Zero && margin <= MaxLayover)
            ? value.ToFrozenDictionary()
            : throw new ArgumentOutOfRangeException(
                nameof(AirportOverrides), "Every airport margin must be positive and no longer than the maximum layover.");
    } = new Dictionary<(AirportCode, BaggageOption), TimeSpan>().ToFrozenDictionary();

    /// <summary>Known ground routes between airports in the same city</summary>
    /// <remarks>Copied when set; at most one route from one airport to another.</remarks>
    /// <exception cref="ArgumentException">Two routes join the same airports in the same direction.</exception>
    public IReadOnlyList<AirportTransfer> Transfers
    {
        get;
        init => field = value.DistinctBy(transfer => (transfer.From, transfer.To)).Count() == value.Count
            ? [.. value]
            : throw new ArgumentException(
                "At most one ground route from one airport to another: which one would a connection pay for?", nameof(Transfers));
    } = [];

    /// <summary>Minimum time between the arrival of one flight and the departure of the next</summary>
    /// <param name="arrival">Airport where the first ticket arrives</param>
    /// <param name="departure">Airport from which the second flight departs</param>
    /// <param name="baggage">The baggages options of the traveler</param>
    /// <returns>
    /// The margin, plus the ground transportation cost if the airports are different.
    /// <see langword="null"/> If the airports are different and there is no known route between them, a connection is not possible
    /// </returns>
    public TimeSpan? MinimumSelfTransfer(AirportCode arrival, AirportCode departure, BaggageOption baggage)
    {
        TimeSpan minimum = AirportOverrides.TryGetValue((departure, baggage), out TimeSpan specific)
            ? specific
            : baggage == BaggageOption.CheckedBaggages ? SelfTransferCheckedBag : SelfTransferCabinOnly;

        if (arrival == departure)
            return minimum;
        return TransferBetween(arrival, departure) is { } transfer ? minimum + transfer.Duration : null;
    }

    /// <summary>
    /// Is a self-transfer possible between this arrival and this departure: with the minimum layover met and a wait time no longer than <see cref="MaxLayover"/>?
    /// </summary>
    public bool AllowsSelfTransfer(
        AirportCode arrivalAirport, DateTimeOffset arrival,
        AirportCode departureAirport, DateTimeOffset departure,
        BaggageOption baggage)
    {
        TimeSpan? minimum = MinimumSelfTransfer(arrivalAirport, departureAirport, baggage);
        TimeSpan layover = departure - arrival;
        return minimum is not null && layover >= minimum && layover <= MaxLayover;
    }

    /// <summary>
    /// Does a wait at one airport call for a hotel night? It must last at least
    /// <see cref="OvernightThreshold"/> AND hold a whole night, in the airport's local time.
    /// </summary>
    /// <remarks>
    /// Landing in Madrid at 08:00 and leaving at 19:00 is eleven hours in the day: no hotel.
    /// Landing at 22:00 and leaving at 06:00 holds the night but is only eight hours: the
    /// traveller waits in the terminal. Landing at 22:00 and leaving at 09:00 is both.
    /// </remarks>
    /// <param name="arrival">The arrival, carrying the local offset of the airport.</param>
    /// <param name="departure">The next departure, from the same airport.</param>
    public bool SpendsTheNight(DateTimeOffset arrival, DateTimeOffset departure)
    {
        if (departure - arrival < OvernightThreshold)
            return false;

        // The first night to start once landed: one that started before cannot be held whole,
        // and if this one is not, no later one is. TimeOnly subtraction runs round the clock,
        // so it also measures a night from 23:00 to 05:00.
        DateTimeOffset nightfall = arrival + (NightStart - TimeOnly.FromTimeSpan(arrival.TimeOfDay));
        DateTimeOffset dawn = nightfall + (NightEnd - NightStart);
        return dawn <= departure;
    }

    /// <summary>The known land route between two airports, if any</summary>
    public AirportTransfer? TransferBetween(AirportCode from, AirportCode to) =>
        Transfers.FirstOrDefault(t => t.From == from && t.To == to);
}
