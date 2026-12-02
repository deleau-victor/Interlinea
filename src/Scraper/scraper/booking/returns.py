"""The way back of a price shown on a results page.

A results page shows each way out priced for the whole round trip, with the way back of that
price undisplayed. The returns page of that way out, pinned, lists the ways back. The booking
panel needs both ways pinned: this is how the worker finds the second.

The cheapest return sold as a SINGLE ticket is chosen: a self transfer return would make the
round trip two tickets, which is not what a verification checks. Measured on 2026-12-02 (ORY→LIM,
UX 1026 + UX 175, back on 21 May): five returns, four of them self transfers, the single ticket
at 930 €, the very price the way out was shown at.
"""

import asyncio
import logging
import time
from collections.abc import Awaitable, Callable
from dataclasses import dataclass

from scraper.api.contract import Journey, Money, PriceQuery, Sighting
from scraper.results.reader import PATIENCE, Patience, read_page
from scraper.results.url import returns_url

logger = logging.getLogger(__name__)


@dataclass(frozen=True)
class ChosenReturn:
    """The way back to pin, and the round trip's price the returns page showed with it."""

    journey: Journey
    price: Money


async def choose_return(
    context,
    query: PriceQuery,
    sighting: Sighting,
    currency: str,
    *,
    patience: Patience = PATIENCE,
    clock: Callable[[], float] = time.monotonic,
    sleep: Callable[[float], Awaitable[None]] = asyncio.sleep,
) -> ChosenReturn | None:
    """The cheapest single-ticket way back of `sighting`'s way out, on the return date of `query`
    (the page the sighting was read on). None when Google offers none: an answer, the round trip
    is not sold as one ticket. Raises `DegradedRegime`, `PageNotReadable`, `QueryNotReadable`
    as a results page does."""
    outbound = sighting.journeys[0]
    read = await read_page(context, returns_url(query, outbound, currency), currency,
                           patience=patience, clock=clock, sleep=sleep)
    route = f"{query.destination}→{query.origin} {query.return_from}, back of {_flights(outbound)}"
    if read is None:
        logger.info("%s: no return offered", route)
        return None

    chosen = cheapest_single_ticket(read.batch.sightings)
    if chosen is None:
        logger.info("%s: no single-ticket return among %s", route, read.describe())
        return None
    logger.info("%s: %s at %s %s, shown at %s; %s", route, _flights(chosen.journey), chosen.price.amount,
                chosen.price.currency, sighting.price.amount, read.describe())
    return chosen


def cheapest_single_ticket(returns: list[Sighting]) -> ChosenReturn | None:
    """The cheapest return that is not a self transfer; the first on the page among equals, since
    Google ranks them."""
    single = [offered for offered in returns if not offered.self_transfer]
    if not single:
        return None
    cheapest = min(single, key=lambda offered: offered.price.amount)
    return ChosenReturn(cheapest.journeys[0], cheapest.price)


def _flights(journey: Journey) -> str:
    return " + ".join(segment.designator for segment in journey.segments)
