"""The way back of a price shown on a results page. The captures are the returns of UX 1026 +
UX 175 (ORY→LIM 2027-04-29, back 2027-05-21), loaded by hand on 2026-12-02: five returns on
screen, the single ticket at 930 €, four self transfers at 1096, 1097, 1108 and 1644 €."""

import json
import logging
from dataclasses import replace
from datetime import date, datetime
from decimal import Decimal
from pathlib import Path

import pytest

from scraper.api.contract import Journey, Money, PriceQuery, Segment, Sighting
from scraper.booking.returns import cheapest_single_ticket, choose_return
from scraper.results.page import PageNotReadable, batch_in_document, read_batch
from scraper.results.reader import DegradedRegime
from scraper.results.url import QueryNotReadable, returns_url
from tests.browser_fakes import (
    SHOPPING_URL,
    FakeClock,
    FakeContext,
    FakePage,
    FakeResponse,
)

FIXTURES = Path(__file__).parent / "fixtures"

QUERY = PriceQuery(
    origin="ORY", destination="LIM", trip_type="RoundTrip",
    departure_from=date(2027, 4, 29), departure_to=date(2027, 4, 29),
    return_from=date(2027, 5, 21), return_to=date(2027, 5, 21), baggage="CabinOnly")

SHOWN = Sighting(
    (Journey((
        Segment("UX 1026", "UX", (), "ORY", "MAD", datetime(2027, 4, 29, 19, 30), datetime(2027, 4, 29, 21, 30), "Economy"),
        Segment("UX 175", "UX", (), "MAD", "LIM", datetime(2027, 4, 29, 23, 45), datetime(2027, 4, 30, 4, 25), "Economy"),
    )),),
    Money(Decimal(930), "EUR"))
"""The way out as the verification job hands it: the Api writes designators with a space."""


def fixture(name: str) -> str:
    return (FIXTURES / name).read_text(encoding="utf-8")


def returns() -> list[Sighting]:
    return read_batch(batch_in_document(fixture("returns_document.html")), "EUR").sightings


def with_batch(batch: list) -> FakeResponse:
    entry = json.dumps([["wrb.fr", None, json.dumps(batch)]])
    return FakeResponse(SHOPPING_URL, f")]}}'\n\n{len(entry)}\n{entry}\n")


@pytest.fixture
def clock():
    return FakeClock()


async def choose(page, clock, query=QUERY):
    return await choose_return(FakeContext(page), query, SHOWN, "EUR", clock=clock, sleep=clock.sleep)


def flights(journey: Journey) -> list[tuple[str, str, str, datetime, datetime]]:
    return [(s.designator, s.origin, s.destination, s.departure_local, s.arrival_local) for s in journey.segments]


# —————————————————————— WHICH RETURN ——————————————————————


async def test_the_cheapest_single_ticket_return_is_chosen_with_its_flights_and_price(clock):
    page = FakePage(clock, document=fixture("returns_document.html"),
                    responses=[FakeResponse(SHOPPING_URL, fixture("returns_shopping_response.txt"))])

    chosen = await choose(page, clock)

    assert flights(chosen.journey) == [
        ("UX176", "LIM", "MAD", datetime(2027, 5, 21, 10, 25), datetime(2027, 5, 22, 5, 10)),
        ("UX1027", "MAD", "ORY", datetime(2027, 5, 22, 7, 55), datetime(2027, 5, 22, 9, 55)),
    ]
    assert chosen.price == Money(Decimal(930), "EUR")


async def test_the_returns_of_the_way_out_shown_are_the_page_loaded(clock):
    page = FakePage(clock, document=fixture("returns_document.html"))

    await choose(page, clock)

    assert page.visited == [returns_url(QUERY, SHOWN.journeys[0], "EUR")]


def test_a_cheaper_self_transfer_is_never_chosen():
    # Make the self transfers the cheapest: 500 for IB 583, 600 for the others. The single ticket stays.
    cheaper = [replace(r, price=Money(Decimal(500 + 100 * (i > 1)), "EUR")) if r.self_transfer else r
               for i, r in enumerate(returns())]

    chosen = cheapest_single_ticket(cheaper)

    assert [s.designator for s in chosen.journey.segments] == ["UX176", "UX1027"]
    assert min(r.price.amount for r in cheaper) == Decimal(500)


def test_the_cheapest_of_several_single_tickets_is_chosen_not_the_first():
    # Two single tickets: the first on the page at 930, a later one made 900.
    offered = returns()
    later = replace(offered[4], self_transfer=False, price=Money(Decimal(900), "EUR"))

    chosen = cheapest_single_ticket([*offered[:4], later])

    assert [s.designator for s in chosen.journey.segments] == ["IB126", "IB579"]


def test_among_equal_prices_the_first_on_the_page_is_chosen():
    offered = returns()
    same_price = replace(offered[4], self_transfer=False, price=Money(Decimal(930), "EUR"))

    chosen = cheapest_single_ticket([*offered[:4], same_price])

    assert [s.designator for s in chosen.journey.segments] == ["UX176", "UX1027"]


# —————————————————————— NO RETURN TO CHOOSE ——————————————————————


async def test_only_self_transfers_offered_is_no_return_and_says_so(clock, caplog):
    batch = batch_in_document(fixture("returns_document.html"))
    batch[2][0][0][7] = [1]
    page = FakePage(clock, document=fixture("returns_document.html"), responses=[with_batch(batch)])

    with caplog.at_level(logging.INFO, logger="scraper.booking.returns"):
        chosen = await choose(page, clock)

    assert chosen is None
    assert "no single-ticket return among 5 prices (5 self transfer)" in caplog.text


async def test_a_returns_page_without_flight_is_no_return(clock):
    page = FakePage(clock, document="<html></html>", rows=False, rendered=fixture("../../results/fixtures/poc_results_without_flights.html"))

    assert await choose(page, clock) is None


async def test_the_choice_is_logged_with_the_price_the_way_out_was_shown_at(clock, caplog):
    page = FakePage(clock, document=fixture("returns_document.html"))

    with caplog.at_level(logging.INFO, logger="scraper.booking.returns"):
        await choose(page, clock)

    assert "LIM→ORY 2027-05-21, back of UX 1026 + UX 175: UX176 + UX1027 at 930 EUR, shown at 930" in caplog.text


# —————————————————————— WHAT IS NOT A CHOICE ——————————————————————


async def test_the_captcha_is_the_degraded_regime(clock):
    page = FakePage(clock, document=fixture("../../results/fixtures/poc_captcha.html"))

    with pytest.raises(DegradedRegime):
        await choose(page, clock)


async def test_returns_displayed_and_none_read_whole_is_not_readable(clock):
    batch = batch_in_document(fixture("returns_document.html"))
    for section in (2, 3):
        for itinerary in batch[section][0]:
            itinerary[0][2][0][8] = None
    page = FakePage(clock, document=fixture("returns_document.html"), responses=[with_batch(batch)])

    with pytest.raises(PageNotReadable, match="5 itineraries left out"):
        await choose(page, clock)


async def test_a_one_way_query_is_refused_before_any_load(clock):
    page = FakePage(clock, document=fixture("returns_document.html"))
    one_way = replace(QUERY, trip_type="OneWay", return_from=None, return_to=None)

    with pytest.raises(QueryNotReadable):
        await choose(page, clock, query=one_way)
    assert page.visited == []
