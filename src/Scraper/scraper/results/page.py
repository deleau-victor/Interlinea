"""A Google Flights results page, read into the prices it shows.

The page arrives in two batches, and the rows displayed are not what the document holds:

- the document carries a first batch in its `ds:1` script: often without the agencies' prices,
  sometimes already the rich one;
- the rich batch then arrives by a `GetShoppingResults` request and the rows are redrawn from it;
  the `ds:1` script is never replaced.

So the rows of the DOM and the `ds:1` script of the same page can belong to two batches
(measured on 2026-12-02: 12 rows shown, 7 of them absent from `ds:1`). The offers are read in
ONE batch, the last received, where each itinerary carries together its flights with their
times, its price and its self-transfer mark. The DOM only says whether Google served its captcha,
or rendered a page without flight.
"""

import json
import re
from dataclasses import dataclass
from datetime import date, datetime, time, timedelta
from decimal import Decimal

from selectolax.lexbor import LexborHTMLParser

from scraper.api.contract import Journey, Money, Segment, Sighting

ROWS_READY = ".eQ35Ce"
"""The mark of a loaded results list; prices still move after it (agencies' come later)."""

PRICE = ".YMlIz.FpEdX"
"""A price displayed on a row: watched only to know when the page stopped moving."""

SHOPPING_RESULTS = "FlightsFrontendService/GetShoppingResults"
"""The request that brings the rich batch. Its path reads `…/travel.frontend.flights.FlightsFrontendService/
GetShoppingResults`: a dot before the service, not a slash."""

_SECTIONS = (2, 3)
"""MEASURED: the batch's "top flights" and "other flights", in the order of the page."""

_FLIGHT_MARKERS = ("li.pIav2d", 'div[jsname="IWWDBc"]', 'div[jsname="YdtKid"]')
_APPLICATION_RENDERED = '[jsname="mG3Az"]'

_DS1_KEY = re.compile(r"key:\s*['\"]ds:1['\"]")
_IATA = re.compile(r"^[A-Z]{3}$")
_LEGROOM = re.compile(r"^(\d+(?:\.\d+)?)\s*in\b")

CABINS = {1: "Economy", 3: "Business"}
"""The cabin code of a flight, in the alphabet of the query. MEASURED: 1 on an economy search,
3 on the same search in business, the only field to move. 2 and 4 were never seen: not assumed."""


class PageNotReadable(Exception):
    """The page was there and could not be read: the layout moved, or it is not what it seems."""


@dataclass(frozen=True)
class BatchRead:
    """What a batch gave: the prices read whole, and how many itineraries were left out."""

    sightings: list[Sighting]
    left_out: int

    @property
    def itineraries(self) -> int:
        return len(self.sightings) + self.left_out


# —————————————————————— THE DOM ——————————————————————


def captcha_served(html: str) -> bool:
    """Google's "unusual traffic" captcha instead of the page: its form, whatever the address."""
    return LexborHTMLParser(html).css_first("form#captcha-form") is not None


def page_without_flights(html: str) -> bool:
    """The page RENDERED and offers no flight: an answer, not a failure.

    It takes a proof that the application rendered, never the absence of a proof of the
    contrary: an empty or truncated page is not "no flight". Markers are looked for as
    ELEMENTS: the flight row's class name appears in the scripts of an empty page too.
    """
    if not html:
        return False
    parser = LexborHTMLParser(html)
    if any(parser.css(marker) for marker in _FLIGHT_MARKERS):
        return False
    return parser.css_first(_APPLICATION_RENDERED) is not None


# —————————————————————— WHERE A BATCH IS ——————————————————————


def batch_in_document(html: str) -> list | None:
    """The batch of the document's `ds:1` script; None without one.

    Raises `PageNotReadable` when the script is there and broken: a batch half read is not "no batch".
    """
    found = _DS1_KEY.search(html)
    if found is None:
        return None
    data = html.find("data:", found.end())
    start = html.find("[", data) if data != -1 else -1
    if start == -1:
        raise PageNotReadable("the ds:1 script holds no data array")
    try:
        return json.loads(html[start:_matching_bracket(html, start) + 1])
    except ValueError as broken:
        raise PageNotReadable(f"the ds:1 script is not readable: {broken}") from broken


def batch_in_response(body: str) -> list | None:
    """The last batch of a `GetShoppingResults` response; None when it holds none.

    The body is `)]}'`, then chunks, each its length on a line and a JSON array on the next.
    A batch is the JSON string at [2] of a "wrb.fr" entry. MEASURED: two batches in one
    response, the same itineraries at the same prices; the last one is taken.
    """
    batches = []
    for line in body.splitlines():
        if not line.startswith("["):
            continue
        try:
            entries = json.loads(line)
        except ValueError as broken:
            raise PageNotReadable(f"a chunk of the shopping response is not readable: {broken}") from broken
        for entry in entries:
            if isinstance(entry, list) and len(entry) > 2 and entry[0] == "wrb.fr" and isinstance(entry[2], str):
                try:
                    batches.append(json.loads(entry[2]))
                except ValueError as broken:
                    raise PageNotReadable(f"a batch of the shopping response is not readable: {broken}") from broken
    return batches[-1] if batches else None


def _matching_bracket(text: str, start: int) -> int:
    """The `]` closing the `[` at `start`, brackets inside JSON strings aside."""
    depth, in_string, escaped = 0, False, False
    for index in range(start, len(text)):
        c = text[index]
        if in_string:
            if escaped:
                escaped = False
            elif c == "\\":
                escaped = True
            elif c == '"':
                in_string = False
        elif c == '"':
            in_string = True
        elif c == "[":
            depth += 1
        elif c == "]":
            depth -= 1
            if depth == 0:
                return index
    raise ValueError("unbalanced brackets")


# —————————————————————— WHAT A BATCH SAYS ——————————————————————


def read_batch(batch: list, currency: str) -> BatchRead:
    """The prices of a batch, in `currency` (the one asked in the page's address), each its way out.

    An itinerary that cannot be read whole (a flight without its times, an unknown cabin, no
    price) is left out and counted: a price on a partial trip would be a wrong price.
    """
    sightings: list[Sighting] = []
    left_out = 0
    for itinerary in _itineraries(batch):
        sighting = _read_itinerary(itinerary, currency)
        if sighting is None:
            left_out += 1
        else:
            sightings.append(sighting)
    return BatchRead(sightings, left_out)


def _itineraries(batch: list) -> list[list]:
    found = []
    for section in _SECTIONS:
        items = _at(_at(batch, section), 0)
        if isinstance(items, list):
            found.extend(item for item in items if isinstance(item, list))
    return found


def _read_itinerary(itinerary: list, currency: str) -> Sighting | None:
    """MEASURED shape: [0][2] the flights, [1][0][1] the price, [7] `[1]` for a self transfer, `[]`
    otherwise (9 of 9 and 18 of 18 rows, on two loads, against the label the row displays)."""
    flights = _at(_at(itinerary, 0), 2)
    price = _at(_at(_at(itinerary, 1), 0), 1)
    if not isinstance(flights, list) or not flights or not isinstance(price, int) or isinstance(price, bool):
        return None
    segments = [_segment(flight) for flight in flights]
    if any(segment is None for segment in segments):
        return None
    return Sighting((Journey(tuple(segments)),), Money(Decimal(price), currency), self_transfer=_at(itinerary, 7) == [1])


def _at(node: object, index: int) -> object:
    return node[index] if isinstance(node, list) and index < len(node) else None


def _segment(flight: object) -> Segment | None:
    """A flight as the batch describes it; None without what nothing replaces: its airports, its
    name, its times, its cabin.

    MEASURED shape: [3] and [6] the airports, [8] and [10] the times, [20] and [21] the dates,
    [22] the carrier selling it and its number, [15] the codeshares, [2] the operator's name,
    [16] the cabin, [17] the aircraft, [14] the legroom, [31] the CO2 in grams, [11] the minutes.
    """
    if not isinstance(flight, list):
        return None
    origin, destination, name = _at(flight, 3), _at(flight, 6), _at(flight, 22)
    if not (_iata(origin) and _iata(destination) and isinstance(name, list) and len(name) >= 2):
        return None
    carrier, number = name[0], name[1]
    departure_day, arrival_day = _day(_at(flight, 20)), _day(_at(flight, 21))
    departure_time, arrival_time = _hm(_at(flight, 8)), _hm(_at(flight, 10))
    cabin = _at(flight, 16)
    if (not isinstance(carrier, str) or not carrier or not isinstance(number, str | int)
            or None in (departure_day, arrival_day, departure_time, arrival_time) or cabin not in CABINS):
        return None
    minutes = _at(flight, 11)
    return Segment(
        designator=f"{carrier}{number}",
        operating_carrier=carrier,
        codeshares=_codeshares(_at(flight, 15)),
        origin=origin,
        destination=destination,
        departure_local=datetime.combine(departure_day, departure_time),
        arrival_local=datetime.combine(arrival_day, arrival_time),
        cabin=CABINS[cabin],
        aircraft=_text(_at(flight, 17)),
        pitch=_centimetres(_text(_at(flight, 14))),
        co2_grams=_integer(_at(flight, 31)),
        announced_duration=timedelta(minutes=minutes) if _integer(minutes) is not None else None,
        operated_by=_text(_at(flight, 2)),
    )


def _iata(value: object) -> bool:
    return isinstance(value, str) and bool(_IATA.match(value))


def _text(value: object) -> str | None:
    return value if isinstance(value, str) and value else None


def _integer(value: object) -> int | None:
    return value if isinstance(value, int) and not isinstance(value, bool) else None


def _codeshares(entries: object) -> tuple[str, ...]:
    if not isinstance(entries, list):
        return ()
    return tuple(f"{entry[0]}{entry[1]}" for entry in entries
                 if isinstance(entry, list) and len(entry) >= 2 and isinstance(entry[0], str) and entry[0])


def _hm(value: object) -> time | None:
    """`[10, 10]` is 10:10. MEASURED: Google drops trailing zeros and writes hour 0 as None."""
    if not isinstance(value, list) or not 1 <= len(value) <= 2:
        return None
    hour = value[0] if value[0] is not None else 0
    minute = (value[1] if len(value) > 1 else 0) or 0
    if not (isinstance(hour, int) and isinstance(minute, int) and 0 <= hour <= 23 and 0 <= minute <= 59):
        return None
    return time(hour, minute)


def _day(value: object) -> date | None:
    if isinstance(value, list) and len(value) == 3 and all(isinstance(part, int) for part in value):
        try:
            return date(*value)
        except ValueError:
            return None
    return None


def _centimetres(legroom: str | None) -> str | None:
    """Google gives the legroom in inches ("32 in"); the domain keeps it in centimetres."""
    found = _LEGROOM.match(legroom or "")
    return str(round(float(found.group(1)) * 2.54)) if found else None
