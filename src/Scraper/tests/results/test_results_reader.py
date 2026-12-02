"""One results page in the browser, without Firefox nor Google: the page is played by a fake that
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
    ROWS_READY,
    SHOPPING_RESULTS,
    PageNotReadable,
    batch_in_document,
)
from scraper.results.reader import DegradedRegime, Patience, read_results
from scraper.results.url import search_url

FIXTURES = Path(__file__).parent / "fixtures"

QUERY = PriceQuery(
    origin="ORY", destination="LIM", trip_type="RoundTrip",
    departure_from=date(2027, 4, 29), departure_to=date(2027, 4, 29),
    return_from=date(2027, 5, 21), return_to=date(2027, 5, 21), baggage="CabinOnly")

SHOPPING_URL = f"https://www.google.com/_/FlightsFrontendUi/data/travel.frontend.flights{SHOPPING_RESULTS}?rt=c"
RENDERED_WITH_ROWS = '<div jsname="mG3Az"><ul><li class="pIav2d">803</li></ul></div>'


def fixture(name: str) -> str:
    return (FIXTURES / name).read_text(encoding="utf-8")


def as_response(document_fixture: str) -> str:
    """A shopping response carrying the batch of a captured document, in the response's framing."""
    entry = json.dumps([["wrb.fr", None, json.dumps(batch_in_document(fixture(document_fixture)))]])
    return f")]}}'\n\n{len(entry)}\n{entry}\n"


class FakeResponse:
    def __init__(self, url: str, body: str | None):
        self.url = url
        self._body = body

    async def text(self) -> str:
        if self._body is None:
            raise PlaywrightError("Response body is unavailable for redirect responses")
        return self._body


class FakePage:
    """`goto` serves the document and, while it loads, the responses the page receives."""

    def __init__(self, clock, *, document="", responses=(), rows=True, rendered=RENDERED_WITH_ROWS,
                 prices=(("€803",),), load_error=None):
        self.clock = clock
        self.document, self.responses, self.rows, self.rendered = document, list(responses), rows, rendered
        self.prices, self.load_error = list(prices), load_error
        self.handlers, self.visited, self.closed, self.polls = [], [], False, 0

    def on(self, event, handler):
        assert event == "response"
        self.handlers.append(handler)

    async def goto(self, url, **options):
        assert options["wait_until"] == "domcontentloaded"
        self.visited.append(url)
        if self.load_error is not None:
            raise self.load_error
        for response in self.responses:
            for handler in self.handlers:
                handler(response)
        return FakeResponse(url, self.document)

    async def wait_for_selector(self, selector, **options):
        assert selector == ROWS_READY
        if not self.rows:
            raise PlaywrightTimeoutError(f"Timeout {options['timeout']}ms exceeded")

    async def content(self):
        return self.rendered

    async def eval_on_selector_all(self, selector, expression):
        """The prices displayed at each poll: the last snapshot stays once the list is spent."""
        self.polls += 1
        return list(self.prices[min(self.polls, len(self.prices)) - 1])

    async def close(self):
        self.closed = True


class FakeClock:
    def __init__(self):
        self.now = 0.0

    def __call__(self) -> float:
        return self.now

    async def sleep(self, seconds: float) -> None:
        self.now += seconds


class FakeContext:
    def __init__(self, page):
        self.page = page

    async def new_page(self):
        return self.page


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
