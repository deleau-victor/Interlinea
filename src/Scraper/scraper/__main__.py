"""`uv run python -m scraper`: the worker, served until it is stopped.

INTERLINEA_API_URL, INTERLINEA_WORKER_TOKEN: the Api and the worker's token.
INTERLINEA_BROWSER_PROFILE: the Chromium profile carrying the Google session (see `scraper.google.browser`).
INTERLINEA_KEEPALIVE_HOURS: how often the session is checked, which keeps it alive; 6 by default.
INTERLINEA_BROWSER_HEADED: 1 shows the browser's window, to watch it while debugging on a desktop.
"""

import asyncio
import logging
import os
import signal
import sys

from scraper.api.client import ApiClient
from scraper.booking.panel_reader import read_panel
from scraper.booking.returns import choose_return
from scraper.google.browser import (
    BrowserNotConfigured,
    ProfileBusy,
    ProfileUnusable,
    browser_headed,
    open_browser,
    profile_path,
)
from scraper.google.session import StealthMissing, check_and_record
from scraper.results.reader import read_results
from scraper.worker import Pace, Readers, serve

logger = logging.getLogger("scraper")


class NotConfigured(RuntimeError):
    """A variable the worker cannot start without."""


def _required(name: str) -> str:
    value = os.environ.get(name)
    if not value:
        raise NotConfigured(f"{name} is not set")
    return value


async def main() -> None:
    api_url, token = _required("INTERLINEA_API_URL"), _required("INTERLINEA_WORKER_TOKEN")
    pace = Pace(keepalive_seconds=float(os.environ.get("INTERLINEA_KEEPALIVE_HOURS", "6")) * 3600)
    profile = profile_path()
    headed = browser_headed()
    if headed:
        logger.warning("browser window shown (debugging): Google sees a browser with a window, not production's")

    task = asyncio.current_task()
    asyncio.get_running_loop().add_signal_handler(signal.SIGTERM, task.cancel)

    async with ApiClient(api_url, token) as client, open_browser(headed=headed) as context:
        readers = Readers(read_results, choose_return, read_panel, lambda ctx: check_and_record(ctx, profile))
        logger.info("serving %s with the profile %s; session checked every %g h", api_url, profile,
                    pace.keepalive_seconds / 3600)
        await serve(client, context, readers, pace=pace)


def run() -> int:
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(name)s: %(message)s")
    try:
        asyncio.run(main())
    except (asyncio.CancelledError, KeyboardInterrupt):
        logger.info("stopped")
    except (NotConfigured, ProfileUnusable, ProfileBusy, BrowserNotConfigured, StealthMissing) as misconfigured:
        logger.error("cannot serve: %s", misconfigured)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(run())
