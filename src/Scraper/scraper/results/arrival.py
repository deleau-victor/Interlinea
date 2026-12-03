"""Where a page landed, and what it holds once it stopped navigating.

Measured on 2026-12-03 under Chromium: right after `domcontentloaded`, Google may send the page on
to another address; reading it then fails ("the page is navigating and changing the content").
The page is read where it landed, once the navigation is over, and every failure says where that
was, so that a page Google sent elsewhere is told apart from a reader's defect.
"""

from urllib.parse import urlsplit

from playwright.async_api import Error as PlaywrightError
from playwright.async_api import TimeoutError as PlaywrightTimeoutError


def landed_on(page) -> str:
    """The host and path the page is at, never its parameters: those of an address Google sends a
    page to may carry the account's email."""
    found = urlsplit(page.url or "")
    return f"{found.hostname or '?'}{found.path}"


async def settled_content(page, timeout_seconds: float) -> str:
    """The page's HTML once its navigation is over: waited for its `load`, read; still navigating,
    waited for again and read once more. A browser error past that is the caller's to say."""
    for attempt in range(2):
        try:
            await page.wait_for_load_state("load", timeout=timeout_seconds * 1000)
        except PlaywrightTimeoutError:
            pass
        try:
            return await page.content()
        except PlaywrightError:
            if attempt:
                raise
    raise AssertionError("unreachable")


def first_line(failure: Exception) -> str:
    """Playwright's own message without the call log it appends."""
    return str(failure).splitlines()[0] if str(failure) else type(failure).__name__
