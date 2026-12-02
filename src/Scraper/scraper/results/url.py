"""The address of a Google Flights results page for a query, as the interface builds it.

The `tfs` parameter is a protobuf, base64url-encoded. Brought from flight-scraper's
`booking_panel.build_tfs`, whose encoding was checked byte for byte against the interface's.
"""

import base64
import re
from dataclasses import dataclass
from datetime import date
from urllib.parse import urlencode

from scraper.api.contract import Journey, PriceQuery

SEARCH_ENDPOINT = "https://www.google.com/travel/flights/search"

BOOKING_ENDPOINT = "https://www.google.com/travel/flights/booking"
"""The booking panel: both ways pinned, the sellers of that round trip."""

OTA_TOKEN = "EgYIACACKAkiAA"
"""The `tfu` token that makes the travel agencies' prices appear. Measured: the session alone
changes no price; with the token, 10 flights at 701 € instead of 18 at 897 €."""

LOCALE = "en-US"
"""The only language the readers understand: its thousands separator and its labels."""

_TRIP_CODES = {"RoundTrip": 1, "OneWay": 2}

_NO_MAX_PRICE = (1 << 64) - 1
"""No maximum price: -1 as an unsigned 64-bit varint. Encoded on 9 bytes (int64 max) instead of
10, the page loads and stays EMPTY, without a word."""


_DESIGNATOR = re.compile(r"^((?!\d{2})[A-Z0-9]{2}) ?(\d{1,4})$")
"""A flight as the Api writes it ("UX 1026") or as Google does ("UX1026"); a carrier code is two
letters or a letter and a digit ("U2"), never two digits. A suffix letter has no place in the
address: such a flight is refused, never pinned without it."""


class QueryNotReadable(ValueError):
    """A query this reader cannot put in an address: a date range, a time filter."""


@dataclass(frozen=True)
class _Flight:
    """A flight pinned in a leg: Google finds it by its airports, its date, its carrier and number."""

    origin: str
    day: date
    destination: str
    carrier: str
    number: str


@dataclass(frozen=True)
class _Leg:
    day: date
    origin: str
    destination: str
    flights: tuple[_Flight, ...] = ()
    """Pinned: the leg is these flights. Empty: Google lists every way to fly it."""


def _varint(n: int) -> bytes:
    out = bytearray()
    while True:
        byte = n & 0x7F
        n >>= 7
        out.append(byte | (0x80 if n else 0))
        if not n:
            return bytes(out)


def _tag(field: int, wire: int) -> bytes:
    return _varint((field << 3) | wire)


def _vfield(field: int, value: int) -> bytes:
    return _tag(field, 0) + _varint(value)


def _sfield(field: int, payload: bytes | str) -> bytes:
    raw = payload.encode() if isinstance(payload, str) else payload
    return _tag(field, 2) + _varint(len(raw)) + raw


def _airport(iata: str) -> bytes:
    return _vfield(1, 1) + _sfield(2, iata)


def _flight(flight: _Flight) -> bytes:
    return (_sfield(1, flight.origin) + _sfield(2, flight.day.isoformat()) + _sfield(3, flight.destination)
            + _sfield(5, flight.carrier) + _sfield(6, flight.number))


def _leg(leg: _Leg) -> bytes:
    pinned = b"".join(_sfield(4, _flight(flight)) for flight in leg.flights)
    return (_sfield(2, leg.day.isoformat()) + pinned
            + _sfield(13, _airport(leg.origin)) + _sfield(14, _airport(leg.destination)))


def build_tfs(legs: list[_Leg], trip: str) -> str:
    """One adult, economy, no maximum price: what the interface sends for a plain search."""
    out = _vfield(1, 28) + _vfield(2, 2)
    for leg in legs:
        out += _sfield(3, _leg(leg))
    out += _vfield(8, 1)                               # one adult
    out += _vfield(9, 1)                               # economy
    out += _vfield(14, 1)
    out += _sfield(16, _vfield(1, _NO_MAX_PRICE))
    out += _vfield(19, _TRIP_CODES[trip])
    return base64.urlsafe_b64encode(out).decode().rstrip("=")


def search_url(query: PriceQuery, currency: str) -> str:
    """The results page of `query`, its prices in `currency`, agencies' prices included.

    A query is read on its exact dates: a range would be several pages, and the Api plans one
    page per query. Time filters are not encoded either: the Api does not send them yet, and a
    filter silently dropped would read flights the traveller excluded.
    """
    return _address(_legs(query), query.trip_type, currency)


def returns_url(query: PriceQuery, outbound: Journey, currency: str) -> str:
    """The returns of a round trip whose way out is `outbound`, pinned: the page lists the ways
    back, each priced for the whole round trip. Measured on 2026-12-02 (ORY→LIM, UX 1026 +
    UX 175): five returns, the cheapest at the very price the way out was shown at."""
    if query.trip_type != "RoundTrip":
        raise QueryNotReadable(f"a {query.trip_type} has no return to choose")
    way_out, way_back = _legs(query)
    pinned = _Leg(way_out.day, way_out.origin, way_out.destination, tuple(_pinned(segment) for segment in outbound.segments))
    return _address([pinned, way_back], query.trip_type, currency)


def booking_url(query: PriceQuery, outbound: Journey, inbound: Journey, currency: str) -> str:
    """The booking panel of a round trip, both ways pinned, its prices in `currency`. The agencies'
    token alone is enough: measured on 2026-12-02, the panel the interface opens with its
    selection context and the one loaded directly show the same 15 sellers at the same prices."""
    if query.trip_type != "RoundTrip":
        raise QueryNotReadable(f"a {query.trip_type} is not verified on a round-trip panel")
    way_out, way_back = _legs(query)
    legs = [_Leg(way_out.day, way_out.origin, way_out.destination, tuple(_pinned(s) for s in outbound.segments)),
            _Leg(way_back.day, way_back.origin, way_back.destination, tuple(_pinned(s) for s in inbound.segments))]
    return _address(legs, query.trip_type, currency, endpoint=BOOKING_ENDPOINT)


def _pinned(segment) -> _Flight:
    found = _DESIGNATOR.match(segment.designator)
    if found is None:
        raise QueryNotReadable(f"the flight {segment.designator!r} cannot be pinned: no carrier and number to give Google")
    return _Flight(segment.origin, segment.departure_local.date(), segment.destination, found.group(1), found.group(2))


def _legs(query: PriceQuery) -> list[_Leg]:
    if query.departure_from != query.departure_to or query.return_from != query.return_to:
        raise QueryNotReadable("a query is read on its exact dates, not over a range")
    if any((query.depart_after, query.arrive_before, query.return_depart_after, query.return_arrive_before)):
        raise QueryNotReadable("time filters are not put in the address yet")
    if query.trip_type not in _TRIP_CODES:
        raise QueryNotReadable(f"unknown trip type {query.trip_type!r}")

    legs = [_Leg(query.departure_from, query.origin, query.destination)]
    if query.trip_type == "RoundTrip":
        if query.return_from is None:
            raise QueryNotReadable("a round trip without a return date")
        legs.append(_Leg(query.return_from, query.destination, query.origin))
    return legs


def _address(legs: list[_Leg], trip: str, currency: str, *, endpoint: str = SEARCH_ENDPOINT) -> str:
    parameters = {
        "tfs": build_tfs(legs, trip),
        "tfu": OTA_TOKEN,
        "hl": LOCALE,
        "gl": "FR",
        "curr": currency,
    }
    return f"{endpoint}?{urlencode(parameters)}"
