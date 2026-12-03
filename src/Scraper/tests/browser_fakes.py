"""A browser page without Chromium nor Google: it serves a captured document and the responses
the page would receive, and a clock that only moves when the reader waits."""

from playwright.async_api import Error as PlaywrightError
from playwright.async_api import TimeoutError as PlaywrightTimeoutError

from scraper.results.page import ROWS_READY

SHOPPING_URL = ("https://www.google.com/_/FlightsFrontendUi/data/travel.frontend.flights.FlightsFrontendService"
                "/GetShoppingResults?f.sid=8894284378764388031&bl=boq_travel-frontend-flights-ui_20261201.02_p0&hl=en-US"
                "&gl=FR&soc-app=162&soc-platform=1&soc-device=1&_reqid=51068&rt=c")
"""The request as captured on 2026-12-02, word for word, never built from the reader's own constant:
built from it, a wrong constant would be tested against itself."""
RENDERED_WITH_ROWS = '<div jsname="mG3Az"><ul><li class="pIav2d">803</li></ul></div>'


class FakeResponse:
    def __init__(self, url: str, body: str | None):
        self.url = url
        self._body = body

    async def text(self) -> str:
        if self._body is None:
            raise PlaywrightError("Response.text: Protocol error (Network.getResponseBody): Component returned failure "
                                  "code: 0x80004005 (NS_ERROR_FAILURE) [nsIStreamListener.onDataAvailable]")
        return self._body


class FakePage:
    """`goto` loads the page and, while it loads, the responses the page receives.

    The navigation's response gives NO body, as Playwright's Firefox gave none (measured on
    2026-12-03); Chromium gives one, but the readers never rely on it. Everything the page carries
    is read in `content()`: the `document` (its `ds:1` script, never replaced) and what was
    `rendered` since.

    As Chromium does (measured on 2026-12-03): right after `domcontentloaded` Google may send the
    page elsewhere; `content()` then fails while it navigates (`navigating` reads), and `url` is
    where it `landed`, the address asked for by default.
    """

    def __init__(self, clock, *, document="", responses=(), rows=True, rendered=RENDERED_WITH_ROWS,
                 prices=(("€803",),), load_error=None, ready=ROWS_READY, landed=None, navigating=0):
        self.clock, self.ready = clock, ready
        self.document, self.responses, self.rows, self.rendered = document, list(responses), rows, rendered
        self.prices, self.load_error = list(prices), load_error
        self.landed, self.navigating, self.url = landed, navigating, "about:blank"
        self.handlers, self.visited, self.closed, self.polls, self.settled = [], [], False, 0, []

    def on(self, event, handler):
        assert event == "response"
        self.handlers.append(handler)

    async def goto(self, url, **options):
        assert options["wait_until"] == "domcontentloaded"
        self.visited.append(url)
        if self.load_error is not None:
            raise self.load_error
        self.url = self.landed or url
        for response in self.responses:
            for handler in self.handlers:
                handler(response)
        return FakeResponse(url, None)

    async def wait_for_selector(self, selector, **options):
        assert selector == self.ready
        if not self.rows:
            raise PlaywrightTimeoutError(f"Timeout {options['timeout']}ms exceeded")

    async def wait_for_load_state(self, state, **options):
        self.settled.append(state)

    async def content(self):
        if self.navigating:
            self.navigating -= 1
            raise PlaywrightError("Page.content: Unable to retrieve content because the page is navigating and changing the content.")
        return self.document + self.rendered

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
    """Hands its pages out in order, one per load: the last one again once they are spent."""

    def __init__(self, *pages):
        self.pages, self.opened = list(pages), 0

    async def new_page(self):
        self.opened += 1
        return self.pages[min(self.opened, len(self.pages)) - 1]
