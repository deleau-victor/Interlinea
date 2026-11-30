namespace Domain.Search;

/// <summary>
/// Where the traveller accepts to land on the way back, relative to the airport they left from.
/// </summary>
public enum ReturnAirportOption
{
    /// <summary>
    /// Any airport of the city left from: leaving Roissy and landing back at Orly is a trip to
    /// Paris and back. The default.
    /// </summary>
    SameCity,

    /// <summary>
    /// The very airport left from, chosen by the traveller: a car parked at Roissy makes a
    /// landing at Orly a trip across Paris to fetch it.
    /// </summary>
    SameAirport
}
