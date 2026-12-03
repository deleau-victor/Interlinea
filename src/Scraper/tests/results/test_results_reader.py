"""One results page in the browser, without Chromium nor Google: the page is played by a fake that
serves the captured document and responses, and a clock that only moves when the reader waits."""

import json
import logging
from datetime import date
from pathlib import Path

import pytest
from playwright.async_api import Error as PlaywrightError
from playwright.async_api import TimeoutError as PlaywrightTimeoutError

from scraper.api.contract import PriceQuery
from scraper.results.page import (
    PageNotReadable,
    batch_in_document,
)
from scraper.results.reader import DegradedRegime, Patience, read_results
from scraper.results.url import search_url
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

def fixture(name: str) -> str:
    return (FIXTURES / name).read_text(encoding="utf-8")


def as_response(document_fixture: str) -> str:
    """A shopping response carrying the batch of a captured document, in the response's framing."""
    entry = json.dumps([["wrb.fr", None, json.dumps(batch_in_document(fixture(document_fixture)))]])
    return f")]}}'\n\n{len(entry)}\n{entry}\n"


@pytest.fixture
def clock():
    return FakeClock()


async def read(page, clock, currency="EUR"):
    return await read_results(FakeContext(page), QUERY, currency, clock=clock, sleep=clock.sleep)


def prices(sightings) -> list[int]:
    return [int(sighting.price.amount) for sighting in sightings]


RICH_RESPONSE = FakeResponse(SHOPPING_URL, fixture("results_shopping_response.txt"))


# —————————————————————— WHICH BATCH ——————————————————————


async def test_the_shopping_response_is_read_not_the_first_batch_of_the_document(clock):
    # The document holds the first batch, 974 the cheapest; the response the rich one, 803.
    page = FakePage(clock, document=fixture("results_document_poor.html"), responses=[RICH_RESPONSE])

    sightings = await read(page, clock)

    assert prices(sightings) == [803, 930, 1125, 1071, 1119, 1124, 1140, 1141, 1165, 1183, 1368, 1690]


async def test_without_a_shopping_response_the_document_is_read(clock):
    # Google sometimes holds the rich batch when it answers: then no response comes.
    page = FakePage(clock, document=fixture("results_document_rich.html"))

    sightings = await read(page, clock)

    assert len(sightings) == 15
    assert min(prices(sightings)) == 803


async def test_the_last_shopping_response_is_read(clock):
    responses = [FakeResponse(SHOPPING_URL, as_response("results_document_poor.html")), RICH_RESPONSE]
    page = FakePage(clock, document=fixture("results_document_poor.html"), responses=responses)

    sightings = await read(page, clock)

    assert min(prices(sightings)) == 803


async def test_other_responses_of_the_page_are_not_read(clock):
    elsewhere = FakeResponse("https://www.google.com/log?format=json", as_response("results_document_rich.html"))
    page = FakePage(clock, document=fixture("results_document_poor.html"), responses=[elsewhere])

    sightings = await read(page, clock)

    assert min(prices(sightings)) == 974


async def test_a_shopping_response_whose_body_is_lost_gives_way_to_an_earlier_batch(clock):
    responses = [RICH_RESPONSE, FakeResponse(SHOPPING_URL, None)]
    page = FakePage(clock, document=fixture("results_document_poor.html"), responses=responses)

    sightings = await read(page, clock)

    assert min(prices(sightings)) == 803


async def test_the_address_loaded_is_the_query_in_the_currency_asked(clock):
    page = FakePage(clock, document=fixture("results_document_rich.html"))

    sightings = await read(page, clock, currency="PEN")

    assert page.visited == [search_url(QUERY, "PEN")]
    assert {s.price.currency for s in sightings} == {"PEN"}


# —————————————————————— WHEN THE PAGE IS DONE ——————————————————————


async def test_the_page_is_read_once_its_prices_stood_still_six_seconds(clock):
    # Moving at the first three polls (0, 0.5, 1.0 s), then still: done at 1.0 + 6.
    page = FakePage(clock, document=fixture("results_document_rich.html"),
                    prices=[("€974",), ("€974", "€931"), ("€803", "€931")])

    await read(page, clock)

    assert clock.now == 7.0


async def test_prices_that_never_settle_are_read_at_the_cap(clock):
    moving = [(f"€{800 + poll}",) for poll in range(100)]
    page = FakePage(clock, document=fixture("results_document_rich.html"), prices=moving)

    sightings = await read(page, clock)

    assert clock.now == 18.0
    assert len(sightings) == 15


async def test_a_custom_patience_is_honoured(clock):
    page = FakePage(clock, document=fixture("results_document_rich.html"))

    await read_results(FakeContext(page), QUERY, "EUR", clock=clock, sleep=clock.sleep,
                       patience=Patience(stable_seconds=2, poll_seconds=1))

    assert clock.now == 2.0


async def test_what_was_read_and_why_the_wait_ended_is_logged(clock, caplog):
    page = FakePage(clock, document=fixture("results_document_poor.html"), responses=[RICH_RESPONSE])

    with caplog.at_level(logging.INFO, logger="scraper.results.reader"):
        await read(page, clock)

    assert "12 prices (4 self transfer), 0 left out, read from the shopping response" in caplog.text
    assert "wait ended stable after 6.0 s" in caplog.text


# —————————————————————— WHAT IS NOT A PRICE LIST ——————————————————————


async def test_the_captcha_instead_of_the_page_is_the_degraded_regime(clock):
    page = FakePage(clock, document=fixture("poc_captcha.html"))

    with pytest.raises(DegradedRegime):
        await read(page, clock)
    assert page.closed


async def test_the_captcha_after_the_load_is_the_degraded_regime(clock):
    page = FakePage(clock, document=fixture("results_document_rich.html"), rows=False, rendered=fixture("poc_captcha.html"))

    with pytest.raises(DegradedRegime):
        await read(page, clock)


async def test_a_page_rendered_without_flight_is_an_empty_list(clock):
    page = FakePage(clock, document="<html></html>", rows=False, rendered=fixture("poc_results_without_flights.html"))

    assert await read(page, clock) == []
    assert page.closed


async def test_no_row_and_no_proof_of_no_flight_is_not_readable(clock):
    page = FakePage(clock, document="<html></html>", rows=False, rendered="<html><body>loading</body></html>")

    with pytest.raises(PageNotReadable, match="no result row"):
        await read(page, clock)


async def test_a_page_that_did_not_load_is_not_readable(clock):
    page = FakePage(clock, load_error=PlaywrightTimeoutError("Timeout 30000ms exceeded"))

    with pytest.raises(PageNotReadable, match="did not load"):
        await read(page, clock)
    assert page.closed


async def test_rows_displayed_and_no_batch_to_read_them_from_is_not_readable(clock):
    page = FakePage(clock, document="<html></html>")

    with pytest.raises(PageNotReadable, match="none read whole"):
        await read(page, clock)


async def test_rows_whose_every_itinerary_is_left_out_are_not_readable(clock):
    batch = batch_in_document(fixture("results_document_rich.html"))
    for section in (2, 3):
        for itinerary in batch[section][0]:
            itinerary[1][0][1] = None
    entry = json.dumps([["wrb.fr", None, json.dumps(batch)]])
    page = FakePage(clock, document=fixture("results_document_poor.html"),
                    responses=[FakeResponse(SHOPPING_URL, f")]}}'\n\n{len(entry)}\n{entry}\n")])

    with pytest.raises(PageNotReadable, match="15 itineraries left out"):
        await read(page, clock)


# —————————————————————— WHERE THE PAGE LANDED ——————————————————————

CONSENT = "https://consent.google.com/ml?continue=https://www.google.com/travel/flights&gl=FR&hl=en-US&pc=trv&cm=2"
"""A page Google may send a load to instead of the results; its parameters say where it came from."""


async def test_a_page_still_navigating_after_the_load_is_read_once_it_landed(clock):
    # Measured on 2026-12-03 under Chromium: right after domcontentloaded, content() fails while
    # Google sends the page on; it is read once the navigation is over, not taken for a bug.
    page = FakePage(clock, document=fixture("results_document_rich.html"), navigating=1)

    sightings = await read(page, clock)

    assert len(sightings) == 15
    assert "load" in page.settled


async def test_a_page_that_never_stops_navigating_is_not_readable_and_says_where_it_was(clock):
    page = FakePage(clock, document=fixture("results_document_rich.html"), navigating=99, landed=CONSENT)

    with pytest.raises(PageNotReadable, match=r"landed on consent\.google\.com/ml"):
        await read(page, clock)
    assert page.closed


async def test_a_page_sent_elsewhere_without_rows_is_not_readable_and_says_where(clock):
    page = FakePage(clock, document="<html></html>", rows=False, rendered="<html><body>Before you continue</body></html>",
                    landed=CONSENT)

    with pytest.raises(PageNotReadable, match=r"no result row.*landed on consent\.google\.com/ml"):
        await read(page, clock)


async def test_where_the_page_landed_never_carries_its_parameters(clock):
    # The parameters of an address Google sends to may carry the account's email.
    page = FakePage(clock, document="<html></html>", rows=False, rendered="<html></html>", landed=CONSENT)

    with pytest.raises(PageNotReadable) as refused:
        await read(page, clock)
    assert "continue=" not in str(refused.value) and "?" not in str(refused.value)


async def test_the_captcha_says_where_it_was_served(clock):
    page = FakePage(clock, document=fixture("poc_captcha.html"), landed="https://www.google.com/sorry/index?continue=x")

    with pytest.raises(DegradedRegime, match=r"landed on www\.google\.com/sorry/index"):
        await read(page, clock)


async def test_a_browser_error_while_reading_is_an_unreadable_page_not_a_bug(clock):
    class BrokenWhileWaiting(FakePage):
        async def eval_on_selector_all(self, selector, expression):
            raise PlaywrightError("Execution context was destroyed, most likely because of a navigation")

    page = BrokenWhileWaiting(clock, document=fixture("results_document_rich.html"))

    with pytest.raises(PageNotReadable, match=r"Execution context was destroyed.*landed on www\.google\.com/travel/flights/search"):
        await read(page, clock)


async def test_a_read_page_says_where_it_landed(clock, caplog):
    page = FakePage(clock, document=fixture("results_document_rich.html"))

    with caplog.at_level(logging.INFO, logger="scraper.results.reader"):
        await read(page, clock)

    assert "on www.google.com/travel/flights/search" in caplog.text
