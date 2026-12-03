"""A booking panel. The captures are the panel of UX 1026 + UX 175 / UX 176 + UX 1027 (ORY↔LIM,
29 April - 21 May 2027), loaded directly with the agencies' token on 2026-12-02. On screen: 15
sellers, Air Europa 974 (Airline), Booking.com 930, Expedia 959, Flightnetwork 930, Trip.com 968,
Mytrip 930, lastminute.com 958, Gotogate 930, eDreams 963, BudgetAir 944, Justfly.com 998, WAYA
1184 ("Self transfer"), Kiwi.com 1502 and eSky 1499 ("Separate tickets booked together"),
travelfrom 989. The booking links' click tokens are scrubbed: the user opened one, it landed on
Booking.com for that round trip."""

import copy
import json
import logging
from dataclasses import replace
from datetime import UTC, date, datetime
from decimal import Decimal
from pathlib import Path

import pytest

from scraper.api.contract import Journey, Money, PriceQuery, Segment
from scraper.booking.panel import (
    options_in_response,
    poor_template_served,
    read_options,
    rows_displayed,
)
from scraper.booking.panel_reader import PoorTemplate, read_panel
from scraper.results.page import PageNotReadable
from scraper.results.reader import DegradedRegime
from scraper.results.url import QueryNotReadable, booking_url
from tests.browser_fakes import FakeClock, FakeContext, FakePage, FakeResponse

FIXTURES = Path(__file__).parent / "fixtures"
RESULTS_FIXTURES = Path(__file__).parents[1] / "results" / "fixtures"

BOOKING_URL = ("https://www.google.com/_/FlightsFrontendUi/data/travel.frontend.flights.FlightsFrontendService"
               "/GetBookingResults?f.sid=9146732405118161329&bl=boq_travel-frontend-flights-ui_20261201.02_p0&hl=en-US"
               "&gl=FR&soc-app=162&soc-platform=1&soc-device=1&_reqid=55923&rt=c")
"""The request as captured on 2026-12-02, word for word: a reader must recognise THIS address."""

QUERY = PriceQuery(
    origin="ORY", destination="LIM", trip_type="RoundTrip",
    departure_from=date(2027, 4, 29), departure_to=date(2027, 4, 29),
    return_from=date(2027, 5, 21), return_to=date(2027, 5, 21), baggage="CabinOnly")


def segment(designator: str, origin: str, destination: str, leaves: datetime, lands: datetime) -> Segment:
    return Segment(designator, designator[:2], (), origin, destination, leaves, lands, "Economy")


OUTBOUND = Journey((segment("UX 1026", "ORY", "MAD", datetime(2027, 4, 29, 19, 30), datetime(2027, 4, 29, 21, 30)),
                    segment("UX 175", "MAD", "LIM", datetime(2027, 4, 29, 23, 45), datetime(2027, 4, 30, 4, 25))))
INBOUND = Journey((segment("UX176", "LIM", "MAD", datetime(2027, 5, 21, 10, 25), datetime(2027, 5, 22, 5, 10)),
                   segment("UX1027", "MAD", "ORY", datetime(2027, 5, 22, 7, 55), datetime(2027, 5, 22, 9, 55))))
"""The way out as the job hands it (the Api's designators), the way back as the returns page read it."""

PANEL_SERVED = (
    "https://www.google.com/travel/flights/booking"
    "?tfs=CBwQAhphEgoyMDI3LTA0LTI5IiAKA09SWRIKMjAyNy0wNC0yORoDTUFEKgJVWDIEMTAyNiIfCgNNQUQSCjIwMjctMDQtMjkaA0xJTSoC"
    "VVgyAzE3NWoHCAESA09SWXIHCAESA0xJTRphEgoyMDI3LTA1LTIxIh8KA0xJTRIKMjAyNy0wNS0yMRoDTUFEKgJVWDIDMTc2IiAKA01BRBIK"
    "MjAyNy0wNS0yMhoDT1JZKgJVWDIEMTAyN2oHCAESA0xJTXIHCAESA09SWUABSAFwAYIBCwj___________8BmAEB"
    "&tfu=EgYIACACKAkiAA&hl=en-US&gl=FR&curr=EUR"
)
"""Loaded by hand on 2026-12-02: the panel above. The interface's own panel, opened by clicking the
return with its selection context, showed the same sellers at the same prices."""

SINGLE_TICKET_SELLERS = [
    ("Air Europa", "Carrier", 974), ("Booking.com", "Ota", 930), ("Expedia", "Ota", 959), ("Flightnetwork", "Ota", 930),
    ("Trip.com", "Ota", 968), ("Mytrip", "Ota", 930), ("lastminute.com", "Ota", 958), ("Gotogate", "Ota", 930),
    ("eDreams", "Ota", 963), ("BudgetAir", "Ota", 944), ("Justfly.com", "Ota", 998), ("travelfrom", "Ota", 989),
]
NOW = datetime(2026, 12, 2, 14, 30, tzinfo=UTC)


def fixture(name: str, folder: Path = FIXTURES) -> str:
    return (folder / name).read_text(encoding="utf-8")


def options() -> list:
    return options_in_response(fixture("panel_booking_response.txt"))


def as_response(sellers: list) -> FakeResponse:
    entry = json.dumps([["wrb.fr", None, json.dumps([None, [sellers]])]])
    return FakeResponse(BOOKING_URL, f")]}}'\n\n{len(entry)}\n{entry}\n")


RICH = '<html><body><div class="AnvSgb"></div><div class="VUq8W"></div></body></html>'
POOR = '<html><body><div class="UUyzUc"><div class="gN1nAc">PU 676</div></div></body></html>'
"""Synthetic: the poorer template's container, as measured on 2026-10-10. No capture of it is fresh."""


def panel(clock, *, rows_html=None, responses=None, **options_) -> FakePage:
    return FakePage(clock, document="<html></html>", ready="div.gN1nAc",
                    rendered=rows_html if rows_html is not None else fixture("panel_rows.html"),
                    responses=responses if responses is not None else [FakeResponse(BOOKING_URL, fixture("panel_booking_response.txt"))],
                    **options_)


@pytest.fixture
def clock():
    return FakeClock()


async def read(clock, *pages):
    return await read_panel(FakeContext(*pages), QUERY, OUTBOUND, INBOUND, "EUR", clock=clock, sleep=clock.sleep, now=lambda: NOW)


# —————————————————————— THE ADDRESS ——————————————————————


def test_the_panel_gets_the_address_google_served():
    assert booking_url(QUERY, OUTBOUND, INBOUND, "EUR") == PANEL_SERVED


def test_a_one_way_is_not_verified_on_a_round_trip_panel():
    with pytest.raises(QueryNotReadable, match="round-trip panel"):
        booking_url(replace(QUERY, trip_type="OneWay", return_from=None, return_to=None), OUTBOUND, INBOUND, "EUR")


# —————————————————————— THE SELLERS ——————————————————————


def test_every_single_ticket_seller_is_read_in_the_order_of_the_page():
    read = read_options(options(), "EUR")

    assert [(o.seller, "Carrier" if o.is_airline else "Ota", int(o.price.amount)) for o in read.offers] == SINGLE_TICKET_SELLERS
    assert (read.lost, read.rows) == (0, 15)


def test_the_sellers_of_separate_tickets_are_left_out_with_their_mark():
    read = read_options(options(), "EUR")

    assert read.separate == [("WAYA", "Self transfer"), ("Kiwi.com", "Separate tickets booked together"),
                             ("eSky", "Separate tickets booked together")]


def test_every_seller_has_its_booking_link_without_a_click():
    links = [o.booking_link for o in read_options(options(), "EUR").offers]

    assert links[1] == "https://www.google.com/travel/clk/f?u=scrubbed-click-token-02"
    assert len(set(links)) == 12


def test_no_checked_bag_is_ever_read_as_included():
    # "1 free carry-on · No checked bags": Air Europa, lastminute.com and Justfly.com say [1]; the
    # twelve others say nothing ("Bag fee info isn't available").
    read = read_options(options(), "EUR")

    assert not any(o.checked_bag_included for o in read.offers)
    assert [o.seller for o in read.offers if o.bag_code == [1]] == ["Air Europa", "lastminute.com", "Justfly.com"]


def test_a_row_without_a_price_is_lost_and_counted():
    broken = copy.deepcopy(options())
    broken[1][7] = None

    read = read_options(broken, "EUR")

    assert "Booking.com" not in [o.seller for o in read.offers]
    assert (read.lost, read.rows) == (1, 15)


def test_the_price_is_in_the_currency_asked():
    assert read_options(options(), "PEN").offers[0].price == Money(Decimal(974), "PEN")


def test_of_two_seller_lists_in_a_response_the_last_is_taken():
    entries = [["wrb.fr", None, json.dumps([None, [options()[:3]]])], ["wrb.fr", None, json.dumps([None, [options()]])]]
    body = ")]}'\n\n" + "\n".join(f"{len(json.dumps([entry]))}\n{json.dumps([entry])}" for entry in entries) + "\n"

    assert len(options_in_response(body)) == 15


def test_a_response_without_sellers_holds_none():
    assert options_in_response(")]}'\n\n27\n[[\"e\",5,null,null,99]]\n") is None


def test_a_broken_response_is_not_taken_for_no_sellers():
    with pytest.raises(PageNotReadable, match="booking response"):
        options_in_response(")]}'\n\n31\n[[\"wrb.fr\",null,\"[\\\"first\\\"\"]]\n")


# —————————————————————— THE TEMPLATE ——————————————————————


def test_the_rich_template_is_not_the_poor_one():
    assert not poor_template_served(fixture("panel_rows.html"))
    assert rows_displayed(fixture("panel_rows.html")) == 15


def test_the_poor_template_is_recognised():
    assert poor_template_served(POOR)


def test_a_page_carrying_both_containers_is_the_rich_one():
    # Measured: the rich panel has no poor container; were both there, its sellers are the rich ones.
    assert not poor_template_served(POOR.replace("</body>", '<div class="AnvSgb"></div></body>'))


# —————————————————————— THE PANEL IN THE BROWSER ——————————————————————


async def test_the_panel_gives_one_ticket_per_single_ticket_seller(clock):
    page = panel(clock)

    tickets = await read(clock, page)

    assert [(t.seller, t.seller_kind, int(t.price.amount)) for t in tickets] == SINGLE_TICKET_SELLERS
    assert page.visited == [PANEL_SERVED]
    assert page.closed


async def test_other_responses_of_the_page_are_not_read(clock):
    # A response that is not the booking results, arriving last, with a list of three sellers.
    elsewhere = as_response(options()[:3])
    elsewhere.url = "https://www.google.com/log?format=json"
    page = panel(clock, responses=[FakeResponse(BOOKING_URL, fixture("panel_booking_response.txt")), elsewhere])

    assert len(await read(clock, page)) == 12


async def test_a_ticket_carries_both_ways_the_link_and_when_it_was_read(clock):
    ticket = (await read(clock, panel(clock)))[1]

    assert ticket.journeys == (OUTBOUND, INBOUND)
    assert (ticket.booking_link, ticket.checked_bag_included, ticket.observed_at) == (
        "https://www.google.com/travel/clk/f?u=scrubbed-click-token-02", False, NOW)


async def test_the_poor_template_is_loaded_again_and_the_rich_one_read(clock, caplog):
    poor, rich = panel(clock, rows_html=POOR), panel(clock)

    with caplog.at_level(logging.WARNING, logger="scraper.booking.panel_reader"):
        tickets = await read(clock, poor, rich)

    assert len(tickets) == 12
    assert (len(poor.visited), len(rich.visited)) == (1, 1)
    assert "poorer panel, load 1 of 3" in caplog.text


async def test_the_poor_template_at_every_load_is_not_read(clock):
    pages = [panel(clock, rows_html=POOR) for _ in range(4)]

    with pytest.raises(PoorTemplate, match="each of 3 loads"):
        await read(clock, *pages)
    assert [len(page.visited) for page in pages] == [1, 1, 1, 0]


async def test_a_seller_row_lost_makes_the_panel_not_readable(clock):
    broken = copy.deepcopy(options())
    broken[1][7] = None

    with pytest.raises(PageNotReadable, match="1 of 15 seller rows lost"):
        await read(clock, panel(clock, responses=[as_response(broken)]))


async def test_more_rows_displayed_than_sellers_in_the_response_is_not_readable(clock):
    shorter = options()[:14]

    with pytest.raises(PageNotReadable, match="15 seller rows displayed, 14 in the booking response"):
        await read(clock, panel(clock, responses=[as_response(shorter)]))


async def test_every_seller_selling_separate_tickets_is_no_ticket(clock):
    separate = copy.deepcopy(options())
    for option in separate:
        option[9] = [2]

    assert await read(clock, panel(clock, responses=[as_response(separate)])) == []


async def test_a_bag_code_never_measured_is_read_as_not_included_and_said(clock, caplog):
    odd = copy.deepcopy(options())
    odd[0][18] = [[1], [2], [3]]

    with caplog.at_level(logging.WARNING, logger="scraper.booking.panel_reader"):
        tickets = await read(clock, panel(clock, responses=[as_response(odd)]))

    assert not tickets[0].checked_bag_included
    assert "checked bag codes never measured, read as not included: [2]" in caplog.text


async def test_the_sellers_are_waited_for_then_not_readable_if_they_never_come(clock):
    with pytest.raises(PageNotReadable, match="no seller list"):
        await read(clock, panel(clock, responses=[]))
    assert clock.now == 12.0


async def test_the_captcha_is_the_degraded_regime(clock):
    page = FakePage(clock, document=fixture("poc_captcha.html", RESULTS_FIXTURES), ready="div.gN1nAc")

    with pytest.raises(DegradedRegime):
        await read(clock, page)


async def test_the_captcha_after_the_load_is_the_degraded_regime(clock):
    page = panel(clock, rows=False, rows_html=fixture("poc_captcha.html", RESULTS_FIXTURES))

    with pytest.raises(DegradedRegime):
        await read(clock, page)


async def test_no_seller_row_is_not_readable(clock):
    with pytest.raises(PageNotReadable, match="no seller row"):
        await read(clock, panel(clock, rows=False, rows_html="<html><body>loading</body></html>"))


# —————————————————————— WHERE THE PANEL LANDED ——————————————————————


async def test_a_panel_still_navigating_after_the_load_is_read_once_it_landed(clock):
    page = panel(clock, navigating=1)

    tickets = await read(clock, page)

    assert len(tickets) == 12
    assert "load" in page.settled


async def test_a_panel_sent_elsewhere_is_not_readable_and_says_where(clock):
    page = panel(clock, rows=False, rows_html="<html><body>Before you continue</body></html>",
                 landed="https://consent.google.com/ml?continue=https://www.google.com/travel/flights")

    with pytest.raises(PageNotReadable, match=r"no seller row.*landed on consent\.google\.com/ml"):
        await read(clock, page)
