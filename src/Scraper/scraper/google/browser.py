"""Chromium on the Google profile: the one profile of the worker, opened as it is.

Chromium, not Firefox: measured on 2026-12-03, Playwright's Firefox gives no response body at all
(neither the document nor the `GetShoppingResults` request, with or without stealth), and the
readers live on those bodies; Chromium gives them all.

The prices of travel agencies only appear to a browser signed in to Google AND not seen as
automated (measured: 4 sellers without either, 13 with both). Hence a profile carrying a Google
session, stealth applied, and Google's consent cookies.

ONE profile, opened directly, never copied: whatever Google rewrites while a page loads (renewed
cookies) stays on the volume. It is provided once by hand, and entertained by the worker's own
visits (see `scraper.google.session`). Brought from flight-scraper's `transport_connecte.py`, without its
seed-and-copies cycle, which served four workers sharing a profile.
"""

import asyncio
import contextlib
import fcntl
import logging
import os
import shutil
from collections.abc import AsyncGenerator

logger = logging.getLogger(__name__)

PROFILE_ENV = "INTERLINEA_BROWSER_PROFILE"
"""The directory of the Chromium profile carrying the Google session. An environment variable, not
a setting of the repository: it holds a live session, so it lives outside, on its own volume.

The session is opened BY HAND, with Playwright's own Chromium (the image's version) not driven:
`chrome --user-data-dir=<profile> --password-store=basic`. Copied from a system Chromium, it would
not work: its cookies are sealed with the desktop's keyring, which Playwright's Chromium cannot open."""

CONSENT_COOKIES = (
    {"name": "CONSENT", "value": "YES+cb.20210720-07-p0.en+FX+410", "domain": ".google.com", "path": "/"},
    {"name": "SOCS", "value": "CAESEwgDEgk0ODE3Nzk3MjQaAmVuIAEaBgiA_LyaBg", "domain": ".google.com", "path": "/"},
)
"""Google's GDPR consent. Without them a page lands on consent.google.com: no booking panel
(measured: 0 seller row), and 99 % of the search timeouts measured from France."""

HEADED_ENV = "INTERLINEA_BROWSER_HEADED"
"""`1` shows the browser's window, to watch what the worker does while debugging on a desktop. Absent
or `0`: no window, as in production. A window does not present itself to Google as a windowless
browser does: what it shows of Google's detection says nothing about production."""

CHROMIUM_LOCKS = ("SingletonLock", "SingletonCookie", "SingletonSocket")
"""Chromium's own locks, dangling links: left by a Chromium that died, they stop every launch on
"the profile appears to be in use"."""

CACHES = (
    "Default/Cache", "Default/Code Cache", "Default/GPUCache", "Default/DawnWebGPUCache",
    "Default/DawnGraphiteCache", "GPUPersistentCache", "GraphiteDawnCache", "component_crx_cache",
)
"""What a Chromium profile accumulates and carries no session (measured on 2026-12-03, a profile
just signed in: 7 MB of Cache, 9 MB of component_crx_cache). Caches only: cookies, local storage,
history and logins are left alone, so that pruning stays harmless even on a profile the worker did
not install. Chromium rebuilds all of these."""


class ProfileUnusable(RuntimeError):
    """The profile is not configured, or not a directory: a configuration error, said loudly."""


class BrowserNotConfigured(RuntimeError):
    """A browser setting the worker does not understand: refused, never guessed."""


class ProfileBusy(RuntimeError):
    """Another process holds the profile: two browsers on one profile would tear its stores."""


def profile_path() -> str:
    """The profile, absolute and resolved: a link and its target are one profile, one lock."""
    configured = os.environ.get(PROFILE_ENV)
    if not configured:
        raise ProfileUnusable(f"no browser profile: {PROFILE_ENV} is not set. Without a Google session the "
                              f"agencies' prices do not appear, and the carriers' would be reported without a word.")
    path = os.path.realpath(configured)
    if not os.path.isdir(path):
        raise ProfileUnusable(f"the browser profile {path!r} ({PROFILE_ENV}) is not a directory.")
    return path


def browser_headed() -> bool:
    """Whether to show the browser's window: `HEADED_ENV` is `1`, absent or `0`, nothing else."""
    value = os.environ.get(HEADED_ENV, "")
    if value not in ("", "0", "1"):
        raise BrowserNotConfigured(f"{HEADED_ENV} is {value!r}: 1 shows the browser's window, 0 or nothing hides it.")
    return value == "1"


def _take_lock(path: str) -> int:
    """Opens the lock file and locks it, without waiting: two local system calls, instant.

    The lock file sits BESIDE the profile, never inside, where pruning goes; `normpath`, so that
    "profile/" and "profile" lock one file.
    """
    descriptor = os.open(os.path.normpath(path) + ".lock", os.O_RDWR | os.O_CREAT, 0o600)
    try:
        fcntl.flock(descriptor, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except BlockingIOError:
        os.close(descriptor)
        raise ProfileBusy(f"the profile {path!r} is held by another process: a second worker, or a check run by hand.") from None
    return descriptor


@contextlib.asynccontextmanager
async def profile_lock(path: str) -> AsyncGenerator[None]:
    """Holds the profile exclusively, or refuses at once: nothing waits on another browser.

    The lock belongs to the open descriptor: closing it releases it, whatever ends the body.
    """
    descriptor = _take_lock(path)
    try:
        yield
    finally:
        os.close(descriptor)


def remove_stale_locks(directory: str) -> None:
    """Removes the locks a dead Chromium left. `lexists`: they are dangling links."""
    for name in CHROMIUM_LOCKS:
        path = os.path.join(directory, name)
        if os.path.lexists(path):
            os.unlink(path)


def prune_caches(directory: str) -> int:
    """Removes the `CACHES` of the profile; a link is unlinked, never followed. Returns how many."""
    removed = 0
    for name in CACHES:
        path = os.path.join(directory, name)
        if os.path.islink(path) or os.path.isfile(path):
            os.unlink(path)
        elif os.path.isdir(path):
            shutil.rmtree(path)
        else:
            continue
        removed += 1
    return removed


def _playwright():
    """Playwright itself (an indirection, so that the tests launch no Chromium)."""
    from playwright.async_api import async_playwright

    return async_playwright()


async def _launch(playwright, directory: str, *, headed: bool):
    """Chromium on `directory`, without its window unless `headed`. The full browser (`channel="chromium"`), the very build
    the session was opened with, not the lighter headless shell Playwright picks otherwise. `en-US`
    is not cosmetic: the price readers only understand its thousands separator, and another locale
    would read 1.234 as 1,234 silently."""
    return await playwright.chromium.launch_persistent_context(
        directory, channel="chromium", headless=not headed, locale="en-US", timezone_id="Europe/Paris",
        viewport={"width": 1920, "height": 1080})


async def _apply_stealth(context) -> None:
    """navigator.webdriver becomes false: half of what makes the agencies' prices appear."""
    from playwright_stealth import Stealth

    await Stealth().apply_stealth_async(context)


@contextlib.asynccontextmanager
async def open_browser(*, headed: bool = False) -> AsyncGenerator[object]:
    """A browser context on the profile, held exclusively, closed then pruned whatever happens;
    its window shown when `headed` (see `HEADED_ENV`).

    Pruning comes after the close, never before: Chromium writes its caches until it exits. A
    pruning that fails is logged and costs nothing else: what the body read stays true.
    """
    path = profile_path()
    async with profile_lock(path):
        await asyncio.to_thread(remove_stale_locks, path)
        try:
            async with _playwright() as playwright:
                context = await _launch(playwright, path, headed=headed)
                try:
                    await _apply_stealth(context)
                    await context.add_cookies(list(CONSENT_COOKIES))
                    yield context
                finally:
                    await context.close()
        finally:
            try:
                await asyncio.to_thread(prune_caches, path)
            except OSError as failure:
                logger.warning("pruning the profile %s failed (%s): its caches will grow until the next one", path, failure)
