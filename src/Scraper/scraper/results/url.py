"""The address of a Google Flights results page for a query, as the interface builds it.

The `tfs` parameter is a protobuf, base64url-encoded. Brought from flight-scraper's
`booking_panel.build_tfs`, whose encoding was checked byte for byte against the interface's.
"""

import base64
from dataclasses import dataclass
from datetime import date
from urllib.parse import urlencode

from scraper.api.contract import PriceQuery

SEARCH_ENDPOINT = "https://www.google.com/travel/flights/search"

OTA_TOKEN = "EgYIACACKAkiAA"
"""The `tfu` token that makes the travel agencies' prices appear. Measured: the session alone
changes no price; with the token, 10 flights at 701 € instead of 18 at 897 €."""

LOCALE = "en-US"
"""The only language the readers understand: its thousands separator and its labels."""

_TRIP_CODES = {"RoundTrip": 1, "OneWay": 2}

_NO_MAX_PRICE = (1 << 64) - 1
"""No maximum price: -1 as an unsigned 64-bit varint. Encoded on 9 bytes (int64 max) instead of
10, the page loads and stays EMPTY, without a word."""


class QueryNotReadable(ValueError):
    """A query this reader cannot put in an address: a date range, a time filter."""


@dataclass(frozen=True)
class _Leg:
    day: date
    origin: str
    destination: str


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


def _leg(leg: _Leg) -> bytes:
    return _sfield(2, leg.day.isoformat()) + _sfield(13, _airport(leg.origin)) + _sfield(14, _airport(leg.destination))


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
    parameters = {
        "tfs": build_tfs(legs, query.trip_type),
        "tfu": OTA_TOKEN,
        "hl": LOCALE,
        "gl": "FR",
        "curr": currency,
    }
    return f"{SEARCH_ENDPOINT}?{urlencode(parameters)}"
