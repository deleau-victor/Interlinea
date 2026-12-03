"""Is the Google session of the profile still alive? One page on myaccount.google.com says it.

The same visit keeps the profile alive: opened as it is, the profile keeps what Google rewrites
while the page loads. Whether that actually extends the session was never measured, hence the
record kept beside the profile and logged at every check: the day a session dies, it says after
how long, and after how long without a visit. Brought from flight-scraper's `check_profil.py`
(`juger`), without its booking-panel measure, which belongs to reading the panel.
"""

import asyncio
import json
import logging
import os
from collections.abc import Callable
from datetime import UTC, datetime
from urllib.parse import urlsplit

from playwright.async_api import Error as PlaywrightError

from scraper.api.contract import SessionState

logger = logging.getLogger(__name__)

MYACCOUNT = "https://myaccount.google.com/"


class StealthMissing(RuntimeError):
    """The browser is seen as automated: a configuration error. A new profile would not change it,
    so it must never be reported as an expired session, which would pause every search for nothing."""


class SessionCheckFailed(RuntimeError):
    """The visit did not land anywhere (timeout, network): nothing was learnt about the session."""


def judge(final_url: str, *, webdriver: bool) -> SessionState:
    """Only landing on myaccount.google.com, over https, attests the session. Anywhere else (the
    sign-in page, a consent page, a captcha) is not taken for alive: a check that concluded "alive"
    on an unexpected page would be as silent as the risk it watches."""
    if webdriver:
        raise StealthMissing("navigator.webdriver is true: stealth is not applied to the browser context.")
    landed = urlsplit(final_url)
    alive = landed.scheme == "https" and landed.hostname == "myaccount.google.com"
    return SessionState.ALIVE if alive else SessionState.EXPIRED


async def check_session(context) -> SessionState:
    """Loads myaccount.google.com and judges where Google left the page."""
    page = await context.new_page()
    try:
        try:
            await page.goto(MYACCOUNT, wait_until="domcontentloaded", timeout=30_000)
        except PlaywrightError as failure:
            raise SessionCheckFailed(f"myaccount.google.com did not load: {failure}") from failure
        await page.wait_for_timeout(3_000)  # Google's redirect to the sign-in page comes after the load
        return judge(page.url, webdriver=await page.evaluate("() => navigator.webdriver"))
    finally:
        await page.close()


def _record_path(profile: str) -> str:
    """Beside the profile, never inside: the profile is the browser's, and pruned."""
    return os.path.normpath(profile) + ".interlinea.json"


def _update_record(profile: str, state: SessionState, at: datetime) -> dict[str, str | None]:
    """Reads the record, moves the last alive visit when the session is alive, writes it back."""
    path = _record_path(profile)
    try:
        with open(path, encoding="utf-8") as file:
            record = json.load(file)
    except FileNotFoundError:
        record = {"installedAt": at.isoformat(), "lastAliveAt": None}
    if state is SessionState.ALIVE:
        record["lastAliveAt"] = at.isoformat()
    with open(path, "w", encoding="utf-8") as file:
        json.dump(record, file)
    return record


async def check_and_record(context, profile: str, *, now: Callable[[], datetime] = lambda: datetime.now(UTC)) -> SessionState:
    """Checks the session, and keeps beside the profile when it was installed (the first check
    that saw it; the installation procedure removes the record with the old profile) and when it
    was last seen alive. A check that learnt nothing writes nothing.

    The record is read and written in a thread: the profile's volume may be slow, and the event
    loop must not wait on it.
    """
    state = await check_session(context)
    at = now()
    record = await asyncio.to_thread(_update_record, profile, state, at)

    age = (at - datetime.fromisoformat(record["installedAt"])).total_seconds() / 3600
    logger.info("session %s | profile age %.1f h | last alive %s", state.value, age, record["lastAliveAt"] or "never")
    return state
