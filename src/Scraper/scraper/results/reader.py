"""One results page in the browser: loaded, watched until it stops moving, read in its last batch.

The rows a page displays are redrawn when the rich batch arrives (see `scraper.results.page`).
The displayed prices only say WHEN the page is done; what is read is the last batch received:
the `GetShoppingResults` response when one came, the document's `ds:1` script otherwise.

The document is read in the page, never in its navigation response: Firefox gives no body for it
(measured on 2026-12-03, a valid results page: `Network.getResponseBody` fails). The page holds the
same `ds:1` script: it is never replaced once the document is parsed (measured on 2026-12-02).

A search page and the returns of a pinned way out are the same kind of page (measured on
2026-12-02): both are read by `read_page`.
"""

import asyncio
import logging
import time
from collections.abc import Awaitable, Callable
from dataclasses import dataclass

from playwright.async_api import Error as PlaywrightError
from playwright.async_api import TimeoutError as PlaywrightTimeoutError
from playwright_recaptcha import recaptchav2
from playwright_recaptcha.errors import RecaptchaTimeoutError

from scraper.api.contract import PriceQuery, Sighting
from scraper.results.arrival import first_line, landed_on, settled_content
from scraper.results.page import (
    PRICE,
    ROWS_READY,
    SHOPPING_RESULTS,
    BatchRead,
    PageNotReadable,
    batch_in_document,
    batch_in_response,
    captcha_served,
    page_without_flights,
    read_batch,
)
from scraper.results.url import search_url

logger = logging.getLogger(__name__)


class DegradedRegime(Exception):
    """Google served its captcha: every page would be the same for a while. The Api pauses."""


@dataclass(frozen=True)
class Patience:
    """How long a page is given. The rows come within seconds; the agencies' prices later, and the
    page is done when its displayed prices have not moved for `stable_seconds`."""

    load_seconds: float = 30
    rows_seconds: float = 12
    poll_seconds: float = 0.5
    stable_seconds: float = 6
    cap_seconds: float = 18


PATIENCE = Patience()
"""What a page is given unless told otherwise."""


@dataclass(frozen=True)
class PageRead:
    """A page read in its last batch, and how: where the batch came from, what ended the wait."""

    batch: BatchRead
    source: str
    ended_by: str
    waited: float
    displayed: int
    landed: str = ""

    def describe(self) -> str:
        sightings = self.batch.sightings
        return (f"{len(sightings)} prices ({sum(s.self_transfer for s in sightings)} self transfer), "
                f"{self.batch.left_out} left out, read from the {self.source}; "
                f"{self.displayed} displayed, wait ended {self.ended_by} after {self.waited:.1f} s, on {self.landed}")


async def read_results(
    context,
    query: PriceQuery,
    currency: str,
    *,
    patience: Patience = PATIENCE,
    clock: Callable[[], float] = time.monotonic,
    sleep: Callable[[float], Awaitable[None]] = asyncio.sleep,
) -> list[Sighting]:
    """The prices the results page of `query` shows, in `currency`: an empty list when Google has
    no flight. Raises `DegradedRegime` on the captcha, `PageNotReadable` when nothing could be
    measured, `QueryNotReadable` for a query no address can say."""
    read = await read_page(context, search_url(query, currency), currency, patience=patience, clock=clock, sleep=sleep)
    if read is None:
        return []
    logger.info("%s→%s %s: %s", query.origin, query.destination, query.departure_from, read.describe())
    return read.batch.sightings


async def read_page(
    context,
    url: str,
    currency: str,
    *,
    patience: Patience = PATIENCE,
    clock: Callable[[], float] = time.monotonic,
    sleep: Callable[[float], Awaitable[None]] = asyncio.sleep,
) -> PageRead | None:
    """The page at `url`, read in its last batch once its prices stood still; None when Google
    rendered it without flight. At least one price read whole, or `PageNotReadable`."""
    page = await context.new_page()
    responses = []
    page.on("response", lambda response: responses.append(response) if SHOPPING_RESULTS in response.url else None)
    try:
        await _load(page, url, patience)
        if captcha_served(await settled_content(page, patience.load_seconds)):
            raise DegradedRegime("Google served its captcha instead of the results")
        if not await _rows_shown(page, patience):
            return None

        ended_by, waited, displayed = await _wait_until_still(page, patience, clock, sleep)
        html = await settled_content(page, patience.load_seconds)
        source, batch = await _last_batch(responses, html)
        read = read_batch(batch, currency) if batch is not None else None
        if read is None or not read.sightings:
            if (read is None or read.itineraries == 0) and page_without_flights(html):
                return None
            raise PageNotReadable(f"rows displayed, none read whole from the {source} "
                                  f"({read.left_out if read else 0} itineraries left out)")
        return PageRead(read, source, ended_by, waited, displayed, landed_on(page))
    except PlaywrightError as failure:
        raise PageNotReadable(f"the browser could not read the page: {first_line(failure)} "
                              f"(landed on {landed_on(page)})") from failure
    except (PageNotReadable, DegradedRegime) as failure:
        raise type(failure)(f"{failure} (landed on {landed_on(page)})") from failure
    finally:
        await page.close()


async def _load(page, url: str, patience: Patience) -> None:
    try:
        loaded = await page.goto(url, wait_until="domcontentloaded", timeout=patience.load_seconds * 1000)
    except PlaywrightError as failure:
        raise PageNotReadable(f"the results page did not load: {failure}") from failure
    if loaded is None:
        raise PageNotReadable("the results page answered no document")


async def _rows_shown(page, patience: Patience) -> bool:
    """True once the results list is there; False when the page rendered without flight. Anything
    else is a captcha or an unreadable page, said as such."""
    try:
        await page.wait_for_selector(ROWS_READY, timeout=patience.rows_seconds * 1000)
        return True
    except PlaywrightTimeoutError:
        rendered = await page.content()
        if captcha_served(rendered):
            # await page.screenshot(path="captcha.png", full_page=True)
            try:
                async with recaptchav2.AsyncSolver(page) as solver:
                    try:
                        await solver.solve_recaptcha()
                    except RecaptchaTimeoutError as exc:
                        raise DegradedRegime("Google CAPTCHA timed out before results were available") from exc
                # await page.screenshot(path="captcha_solved.png", full_page=True)
                await page.wait_for_selector(ROWS_READY, timeout=patience.rows_seconds * 1000)
            except PlaywrightTimeoutError:
                current_html = await page.content()
                if captcha_served(current_html):
                    raise DegradedRegime("Google still shows its captcha") from None
                if page_without_flights(current_html):
                    # await page.screenshot(path="no_flights.png", full_page=True)
                    return False
                raise PageNotReadable(
                    f"no result row within {patience.rows_seconds:g} s after the second wait, "
                    "and no proof the page has no flight"
                ) from None
            return True

        if page_without_flights(rendered):
            return False
        raise PageNotReadable(f"no result row within {patience.rows_seconds:g} s, and no proof the page has no flight") from None


async def _wait_until_still(page, patience: Patience, clock, sleep) -> tuple[str, float, int]:
    """Until the displayed prices have not moved for `stable_seconds`, at most `cap_seconds`.
    Returns what ended the wait, after how long, and how many prices were displayed."""
    start = clock()
    shown, since = None, start
    while True:
        prices = await page.eval_on_selector_all(PRICE, "nodes => nodes.map(node => node.textContent)")
        now = clock()
        if prices != shown:
            shown, since = prices, now
        elif now - since >= patience.stable_seconds:
            return "stable", now - start, len(shown)
        if now - start >= patience.cap_seconds:
            return "at the cap", now - start, len(shown)
        await sleep(patience.poll_seconds)


async def _last_batch(responses, page_html: str) -> tuple[str, list | None]:
    """The batch of the last shopping response that holds one, or the document's, read in the page."""
    for response in reversed(responses):
        try:
            body = await response.text()
        except PlaywrightError as failure:
            logger.warning("a shopping response could not be read (%s): an earlier batch is read", failure)
            continue
        batch = batch_in_response(body)
        if batch is not None:
            return "shopping response", batch
    return "document", batch_in_document(page_html)
