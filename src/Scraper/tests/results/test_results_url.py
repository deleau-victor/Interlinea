"""The address of a results page. The expected strings reached Google: no guess about the encoding."""

import base64
from dataclasses import replace
from datetime import date, time
from urllib.parse import parse_qs, urlsplit

import pytest

from scraper.api.contract import PriceQuery
from scraper.results.url import OTA_TOKEN, QueryNotReadable, _Leg, build_tfs, search_url

ORLY_TO_LIMA = PriceQuery(
    origin="ORY", destination="LIM", trip_type="RoundTrip",
    departure_from=date(2027, 4, 29), departure_to=date(2027, 4, 29),
    return_from=date(2027, 5, 21), return_to=date(2027, 5, 21), baggage="CabinOnly")

SERVED = (
    "https://www.google.com/travel/flights/search"
    "?tfs=CBwQAhoeEgoyMDI3LTA0LTI5agcIARIDT1JZcgcIARIDTElNGh4SCjIwMjctMDUtMjFqBwgBEgNMSU1yBwgBEgNPUllAAUgBcAGCAQsI____________AZgBAQ"
    "&tfu=EgYIACACKAkiAA&hl=en-US&gl=FR&curr=EUR"
)
"""Loaded by hand on 2026-12-02: Google served its results, 15 rows, agencies' prices among them."""

UNPINNED_RETURN = "Gh4SCjIwMjctMDUtMjFqBwgBEgNMSU1yBwgBEgNNQUQ"
"""The unpinned way back, Lima to Madrid on 2027-05-21, inside a tfs that reached Google on
2026-10-08 (flight-scraper's HALF_PINNED): it listed the ways back."""


def _raw(tfs: str) -> bytes:
    return base64.urlsafe_b64decode(tfs + "=" * (-len(tfs) % 4))


def test_a_round_trip_gets_the_address_google_served():
    assert search_url(ORLY_TO_LIMA, "EUR") == SERVED


def test_the_currency_asked_is_the_currency_of_the_address():
    asked = parse_qs(urlsplit(search_url(ORLY_TO_LIMA, "PEN")).query)

    assert (asked["curr"], asked["tfu"], asked["hl"]) == (["PEN"], [OTA_TOKEN], ["en-US"])


def test_an_unpinned_leg_is_encoded_as_google_encodes_it():
    one_way = build_tfs([_Leg(date(2027, 5, 21), "LIM", "MAD")], "OneWay")

    assert _raw(UNPINNED_RETURN)[:-1] in _raw(one_way)


def test_a_one_way_carries_one_leg_and_trip_code_2():
    one_way = replace(ORLY_TO_LIMA, trip_type="OneWay", return_from=None, return_to=None)

    raw = _raw(parse_qs(urlsplit(search_url(one_way, "EUR")).query)["tfs"][0])

    assert raw.count(b"\x1a\x1e") == 1           # one leg: field 3, 30 bytes
    assert raw.endswith(b"\x98\x01\x02")          # field 19: trip 2


def test_no_maximum_price_is_ten_bytes_long():
    # On nine bytes, Google serves an EMPTY page, without a word.
    raw = _raw(build_tfs([_Leg(date(2027, 4, 29), "ORY", "LIM")], "OneWay"))

    start = raw.index(b"\x82\x01")                # field 16
    payload = raw[start + 3:start + 3 + raw[start + 2]]
    assert payload == b"\x08" + b"\xff" * 9 + b"\x01"


@pytest.mark.parametrize("change", [
    {"departure_to": date(2027, 4, 30)},
    {"return_to": date(2027, 5, 22)},
], ids=["departure range", "return range"])
def test_a_date_range_is_refused(change):
    # One page per query: a range would be several, and the Api plans them one by one.
    with pytest.raises(QueryNotReadable, match="exact dates"):
        search_url(replace(ORLY_TO_LIMA, **change), "EUR")


@pytest.mark.parametrize("field", ["depart_after", "arrive_before", "return_depart_after", "return_arrive_before"])
def test_a_time_filter_is_refused_not_dropped(field):
    # Dropped, it would read flights the traveller excluded.
    with pytest.raises(QueryNotReadable, match="time filters"):
        search_url(replace(ORLY_TO_LIMA, **{field: time(8)}), "EUR")


def test_an_unknown_trip_type_is_refused():
    with pytest.raises(QueryNotReadable, match="trip type"):
        search_url(replace(ORLY_TO_LIMA, trip_type="MultiCity"), "EUR")


def test_a_round_trip_without_a_return_date_is_refused():
    with pytest.raises(QueryNotReadable, match="return date"):
        search_url(replace(ORLY_TO_LIMA, return_from=None, return_to=None), "EUR")
