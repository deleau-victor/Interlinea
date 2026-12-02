"""A booking panel, read into its sellers.

The panel's document holds no seller: they come by a `GetBookingResults` request, whose second
batch lists them in the order of the page (measured on 2026-12-02: 15 sellers, the same names,
prices and order as on screen). For each seller the batch gives its name and whether it is the
airline, its price, a booking link that needs no click (`/travel/clk/f?u=…`, measured: it lands on
the seller's page for that round trip), a mark when the seller sells it as separate tickets, and
its baggage.

The DOM only says which template Google served, and how many seller rows it displayed.
"""

import json
from dataclasses import dataclass, field
from decimal import Decimal
from urllib.parse import urlencode

from selectolax.lexbor import LexborHTMLParser

from scraper.api.contract import Money
from scraper.results.page import PageNotReadable

BOOKING_RESULTS = "FlightsFrontendService/GetBookingResults"
"""The request that brings the sellers. Its path reads `…/travel.frontend.flights.FlightsFrontendService/
GetBookingResults`: a dot before the service, not a slash."""

PANEL_READY = "div.gN1nAc"
"""A seller row, in either template: the panel has rendered."""

_POOR_TEMPLATE = "div.UUyzUc"
_RICH_TEMPLATE = ("div.AnvSgb", "div.VUq8W")

SEPARATE_TICKETS = {1: "Self transfer", 2: "Separate tickets booked together"}
"""The seller's mark, `[9]`: it sells the round trip as several tickets. MEASURED on 2026-12-02:
`[1]` on WAYA ("Self transfer"), `[2]` on Kiwi.com and eSky; null on the 12 others."""

NO_CHECKED_BAG = [1]
"""The checked bag code, `[18][1]`, of a fare without one. MEASURED on 2026-12-02: Air Europa,
lastminute.com and Justfly.com, "1 free carry-on · No checked bags" on screen, a Lite fare on the
airline's site. The code of a fare WITH one was never seen: not assumed."""


@dataclass(frozen=True)
class SellerOffer:
    """One seller's price for the round trip the panel pins."""

    seller: str
    is_airline: bool
    price: Money
    checked_bag_included: bool
    booking_link: str | None
    bag_code: object = None
    """`[18][1]` as read: kept to say, in the logs, a code that was never measured."""


@dataclass(frozen=True)
class PanelRead:
    """The sellers read, those left out as separate tickets (with their mark), and the rows lost."""

    offers: list[SellerOffer]
    separate: list[tuple[str, str]] = field(default_factory=list)
    lost: int = 0

    @property
    def rows(self) -> int:
        return len(self.offers) + len(self.separate) + self.lost


# —————————————————————— THE DOM ——————————————————————


def poor_template_served(html: str) -> bool:
    """Google's older panel, 2 to 4 sellers where the rich one shows 13 (measured 2026-10-10): its
    own container is there, the rich one's is not. Elements, never strings: both class names
    appear in the style sheets of both templates."""
    parser = LexborHTMLParser(html)
    return (parser.css_first(_POOR_TEMPLATE) is not None
            and not any(parser.css_first(selector) is not None for selector in _RICH_TEMPLATE))


def rows_displayed(html: str) -> int:
    return len(LexborHTMLParser(html).css(PANEL_READY))


# —————————————————————— THE RESPONSE ——————————————————————


def options_in_response(body: str) -> list | None:
    """The seller options of a `GetBookingResults` response; None when it holds none.

    The body is `)]}'` then chunks, as a shopping response. MEASURED: two "wrb.fr" batches, the
    first describing the itinerary, the second the sellers at [1][0]. The batch whose [1][0] is a
    list of sellers is taken, the last one if several are.
    """
    found = None
    for line in body.splitlines():
        if not line.startswith("["):
            continue
        try:
            entries = json.loads(line)
        except ValueError as broken:
            raise PageNotReadable(f"a chunk of the booking response is not readable: {broken}") from broken
        for entry in entries:
            if not (isinstance(entry, list) and len(entry) > 2 and entry[0] == "wrb.fr" and isinstance(entry[2], str)):
                continue
            try:
                batch = json.loads(entry[2])
            except ValueError as broken:
                raise PageNotReadable(f"a batch of the booking response is not readable: {broken}") from broken
            options = _at(_at(batch, 1), 0)
            if isinstance(options, list) and options and all(_seller(option) is not None for option in options[:1]):
                found = options
    return found


def read_options(options: list, currency: str) -> PanelRead:
    """Every seller of the panel, in `currency` (the one asked in its address). A seller selling it
    as separate tickets is left out with its mark: this slice verifies single tickets. A row
    without a seller's name or a price is LOST, and counted: the caller decides (all or nothing)."""
    offers, separate, lost = [], [], 0
    for option in options:
        seller, price = _seller(option), _price(option)
        if seller is None or price is None:
            lost += 1
            continue
        mark = _at(option, 9)
        if mark is not None:
            separate.append((seller[0], SEPARATE_TICKETS.get(_at(mark, 0), f"mark {mark!r}")))
            continue
        bag = _at(_at(option, 18), 1)
        offers.append(SellerOffer(
            seller=seller[0],
            is_airline=seller[1],
            price=Money(Decimal(price), currency),
            checked_bag_included=False,
            booking_link=_link(option),
            bag_code=bag,
        ))
    return PanelRead(offers, separate, lost)


def _at(node: object, index: int) -> object:
    return node[index] if isinstance(node, list) and index < len(node) else None


def _seller(option: object) -> tuple[str, bool] | None:
    """`[1][0]`: `["UX", "Air Europa", null, true]`, the code, the name, the airline flag."""
    first = _at(_at(option, 1), 0)
    name = _at(first, 1)
    return (name, _at(first, 3) is True) if isinstance(name, str) and name else None


def _price(option: object) -> int | None:
    price = _at(_at(_at(option, 7), 0), 1)
    return price if isinstance(price, int) and not isinstance(price, bool) else None


def _link(option: object) -> str | None:
    """`[5][2]`: the address and its parameters, `["https://www.google.com/travel/clk/f", [["u", "…"]]]`."""
    target = _at(_at(option, 5), 2)
    address, parameters = _at(target, 0), _at(target, 1)
    if not isinstance(address, str) or not address.startswith("https://") or not isinstance(parameters, list):
        return None
    pairs = [(pair[0], pair[1]) for pair in parameters
             if isinstance(pair, list) and len(pair) == 2 and all(isinstance(part, str) for part in pair)]
    return f"{address}?{urlencode(pairs)}" if pairs else address
