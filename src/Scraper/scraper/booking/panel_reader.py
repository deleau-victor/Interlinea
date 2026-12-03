"""One booking panel in the browser: loaded, its template checked, its sellers read.

Google serves an older, poorer template about one load in five (2 to 4 sellers instead of 13,
measured 2026-10-17 and 2026-11-06): a draw, not a state, and the next load usually brings the
rich one back. The panel alone is loaded again, a few times: a retry by the Api would load the
returns page again too, one Google load spent for nothing.

All or nothing (design § 14.3): a seller row lost may be the cheapest one, so a panel with a lost
row is not readable, never read short.
"""

import asyncio
import logging
import time
from collections.abc import Awaitable, Callable
from dataclasses import dataclass
from datetime import UTC, datetime

from playwright.async_api import Error as PlaywrightError
from playwright.async_api import TimeoutError as PlaywrightTimeoutError

from scraper.api.contract import Journey, PriceQuery, Ticket
from scraper.booking.panel import (
    BOOKING_RESULTS,
    NO_CHECKED_BAG,
    PANEL_READY,
    PanelRead,
    options_in_response,
    poor_template_served,
    read_options,
    rows_displayed,
)
from scraper.results.arrival import first_line, landed_on, settled_content
from scraper.results.page import PageNotReadable, captcha_served
from scraper.results.reader import DegradedRegime
from scraper.results.url import booking_url

logger = logging.getLogger(__name__)


class PoorTemplate(PageNotReadable):
    """Google served its poorer panel at every attempt: its 2 to 4 sellers would be read as all."""


@dataclass(frozen=True)
class PanelPatience:
    """How long a panel is given, and how many loads. MEASURED (2026-10-10, 16 loads): when the
    panel comes, it comes within 1.0 to 6.4 s; waiting longer never brought a missing one."""

    load_seconds: float = 30
    ready_seconds: float = 12
    sellers_seconds: float = 12
    poll_seconds: float = 0.5
    attempts: int = 3


PANEL_PATIENCE = PanelPatience()


async def read_panel(
    context,
    query: PriceQuery,
    outbound: Journey,
    inbound: Journey,
    currency: str,
    *,
    patience: PanelPatience = PANEL_PATIENCE,
    clock: Callable[[], float] = time.monotonic,
    sleep: Callable[[float], Awaitable[None]] = asyncio.sleep,
    now: Callable[[], datetime] = lambda: datetime.now(UTC),
) -> list[Ticket]:
    """The single tickets the panel of this round trip sells, one per seller, in `currency`: an
    empty list when every seller sells it as separate tickets. Raises `DegradedRegime` on the
    captcha, `PoorTemplate` when every attempt got the poorer panel, `PageNotReadable` otherwise."""
    url = booking_url(query, outbound, inbound, currency)
    route = f"{query.origin}↔{query.destination} {_flights(outbound)} / {_flights(inbound)}"
    for attempt in range(1, patience.attempts + 1):
        read = await _attempt(context, url, currency, patience, clock, sleep)
        if read is not None:
            break
        logger.warning("%s: Google served its poorer panel, load %d of %d", route, attempt, patience.attempts)
    else:
        raise PoorTemplate(f"the poorer panel at each of {patience.attempts} loads")

    sellers, displayed = read
    if sellers.lost:
        raise PageNotReadable(f"{sellers.lost} of {sellers.rows} seller rows lost: the cheapest may be among them")
    if displayed > sellers.rows:
        raise PageNotReadable(f"{displayed} seller rows displayed, {sellers.rows} in the booking response")

    observed_at = now()
    tickets = [Ticket(
        journeys=(outbound, inbound),
        price=offer.price,
        seller=offer.seller,
        seller_kind="Carrier" if offer.is_airline else "Ota",
        checked_bag_included=offer.checked_bag_included,
        observed_at=observed_at,
        booking_link=offer.booking_link,
    ) for offer in sellers.offers]
    _log(route, sellers, tickets)
    return tickets


async def _attempt(context, url: str, currency: str, patience: PanelPatience, clock, sleep) -> tuple[PanelRead, int] | None:
    """One load of the panel: its sellers and how many rows it displayed; None on the poorer template."""
    page = await context.new_page()
    responses = []
    page.on("response", lambda response: responses.append(response) if BOOKING_RESULTS in response.url else None)
    try:
        await _load(page, url, patience)
        if captcha_served(await settled_content(page, patience.load_seconds)):
            raise DegradedRegime("Google served its captcha instead of the booking panel")
        try:
            await page.wait_for_selector(PANEL_READY, timeout=patience.ready_seconds * 1000)
        except PlaywrightTimeoutError:
            if captcha_served(await settled_content(page, patience.load_seconds)):
                raise DegradedRegime("Google served its captcha after the booking panel loaded") from None
            raise PageNotReadable(f"no seller row within {patience.ready_seconds:g} s") from None
        if poor_template_served(await settled_content(page, patience.load_seconds)):
            return None

        options = await _sellers(responses, patience, clock, sleep)
        if options is None:
            raise PageNotReadable(f"no seller list in a booking response within {patience.sellers_seconds:g} s")
        return read_options(options, currency), rows_displayed(await settled_content(page, patience.load_seconds))
    except PlaywrightError as failure:
        raise PageNotReadable(f"the browser could not read the booking panel: {first_line(failure)} "
                              f"(landed on {landed_on(page)})") from failure
    except (PageNotReadable, DegradedRegime) as failure:
        raise type(failure)(f"{failure} (landed on {landed_on(page)})") from failure
    finally:
        await page.close()


async def _load(page, url: str, patience: PanelPatience) -> None:
    """Loads the panel. Its document is never read from the navigation's response, which Firefox
    gives no body for (measured on 2026-12-03): what the page holds is read in the page."""
    try:
        loaded = await page.goto(url, wait_until="domcontentloaded", timeout=patience.load_seconds * 1000)
    except PlaywrightError as failure:
        raise PageNotReadable(f"the booking panel did not load: {failure}") from failure
    if loaded is None:
        raise PageNotReadable("the booking panel answered no document")


async def _sellers(responses, patience: PanelPatience, clock, sleep) -> list | None:
    """The sellers of the last booking response holding them, waited for at most `sellers_seconds`:
    the rows render from it, so it is usually there already."""
    start = clock()
    while True:
        for response in reversed(responses):
            try:
                options = options_in_response(await response.text())
            except PlaywrightError as failure:
                logger.warning("a booking response could not be read (%s)", failure)
                continue
            if options is not None:
                return options
        if clock() - start >= patience.sellers_seconds:
            return None
        await sleep(patience.poll_seconds)


def _log(route: str, sellers: PanelRead, tickets: list[Ticket]) -> None:
    cheapest = min((ticket.price.amount for ticket in tickets), default=None)
    logger.info("%s: %d sellers, cheapest %s; left out as separate tickets: %s", route, len(tickets), cheapest,
                ", ".join(f"{name} ({mark})" for name, mark in sellers.separate) or "none")
    unmeasured = sorted({repr(offer.bag_code) for offer in sellers.offers if offer.bag_code not in (None, NO_CHECKED_BAG)})
    if unmeasured:
        logger.warning("%s: checked bag codes never measured, read as not included: %s", route, ", ".join(unmeasured))


def _flights(journey: Journey) -> str:
    return " + ".join(segment.designator for segment in journey.segments)
