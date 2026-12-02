"""The worker's loop: claim a job from the Api, read Google, report what was read.

One browser for the whole run, on the one profile. Between jobs, the Google session is checked
every `keepalive_seconds`: the same visit keeps the profile alive. While the session is expired,
nothing is claimed: results read without a session would carry the carriers' prices alone,
without a word.

Each page loaded is a load: when it closes, the worker reports progress (loads done, the mean
load time measured), which also renews the lease. A load lasts a minute at most, the lease two.
"""

import asyncio
import logging
import time
from collections.abc import Awaitable, Callable
from dataclasses import dataclass
from typing import Any

import httpx

from scraper.api.client import ApiClient, LeaseLost
from scraper.api.contract import ClaimedJob, JobKind, Result, SessionState
from scraper.google.session import SessionCheckFailed
from scraper.results.page import PageNotReadable
from scraper.results.reader import DegradedRegime
from scraper.results.url import QueryNotReadable

logger = logging.getLogger(__name__)


@dataclass(frozen=True)
class Readers:
    """What the worker does with a browser context: the readers of each page, and the session check."""

    read_results: Callable[..., Awaitable[Any]]
    choose_return: Callable[..., Awaitable[Any]]
    read_panel: Callable[..., Awaitable[Any]]
    check_session: Callable[[Any], Awaitable[SessionState]]


@dataclass(frozen=True)
class Pace:
    """How often, how long. `keepalive_seconds` comes from INTERLINEA_KEEPALIVE_HOURS (6 h)."""

    keepalive_seconds: float = 6 * 3600
    recheck_seconds: float = 60
    """After a session check that learnt nothing (no network): try again this soon, not in 6 hours."""
    idle_seconds: float = 5
    """After a claim answered with nothing: the Api waits already when its queue is empty, but answers
    at once while its circuit breaker is open."""
    backoff_seconds: float = 5
    backoff_max_seconds: float = 60
    report_attempts: int = 5


async def serve(
    client: ApiClient,
    context,
    readers: Readers,
    *,
    pace: Pace = Pace(),
    clock: Callable[[], float] = time.monotonic,
    sleep: Callable[[float], Awaitable[None]] = asyncio.sleep,
    running: Callable[[], bool] = lambda: True,
) -> None:
    """Serves jobs until `running` says stop (or the task is cancelled)."""
    meter = LoadMeter(clock)
    alive, next_check, backoff = False, clock(), pace.backoff_seconds
    while running():
        if clock() >= next_check:
            state = await _check_session(client, context, readers)
            if state is not None:
                alive = state is SessionState.ALIVE
            next_check = clock() + (pace.keepalive_seconds if state is not None else pace.recheck_seconds)
        if not alive:
            await sleep(max(next_check - clock(), 0))
            continue

        try:
            job = await client.claim()
        except httpx.HTTPError as failure:
            logger.warning("the Api could not be reached to claim (%s): again in %g s", failure, backoff)
            await sleep(backoff)
            backoff = min(backoff * 2, pace.backoff_max_seconds)
            continue
        backoff = pace.backoff_seconds
        if job is None:
            await sleep(pace.idle_seconds)
            continue

        try:
            result = await run_job(job, CountingContext(context, meter, _progress(client, job, meter)), readers)
            await _report(client, job, result, pace, sleep)
        except LeaseLost as lost:
            logger.warning("%s: dropped, %s", _named(job), lost)


async def run_job(job: ClaimedJob, context, readers: Readers) -> Result:
    """What the worker made of one job: read, could not measure (and why), or degraded. A lost lease
    goes through: there is no one left to report to."""
    lease = job.lease_id
    try:
        if job.kind is JobKind.SEARCH:
            return Result.page_read(lease, await readers.read_results(context, job.query, job.currency))
        chosen = await readers.choose_return(context, job.query, job.sighting, job.currency)
        if chosen is None:
            logger.info("%s: no single-ticket return, so no single ticket to verify", _named(job))
            return Result.panel_read(lease, [])
        return Result.panel_read(lease, await readers.read_panel(
            context, job.query, job.sighting.journeys[0], chosen.journey, job.currency))
    except LeaseLost:
        raise
    except DegradedRegime as degraded:
        logger.warning("%s: Google's degraded regime: %s", _named(job), degraded)
        return Result.degraded(lease, str(degraded))
    except (PageNotReadable, QueryNotReadable) as unreadable:
        logger.warning("%s: could not measure: %s", _named(job), unreadable)
        return Result.failed(lease, f"{type(unreadable).__name__}: {unreadable}")
    except Exception as bug:
        logger.exception("%s: failed unexpectedly", _named(job))
        return Result.failed(lease, f"unexpected {type(bug).__name__}: {bug}")


async def _check_session(client: ApiClient, context, readers: Readers) -> SessionState | None:
    """The session's state, reported to the Api; None when the check learnt nothing."""
    try:
        state = await readers.check_session(context)
    except SessionCheckFailed as failure:
        logger.warning("the session check learnt nothing (%s)", failure)
        return None
    try:
        await client.report_session(state)
    except httpx.HTTPError as failure:
        logger.warning("the session state %s could not be reported (%s)", state.value, failure)
    if state is SessionState.EXPIRED:
        logger.error("the Google session is expired: nothing is claimed until a new profile is provided")
    return state


async def _report(client: ApiClient, job: ClaimedJob, result: Result, pace: Pace, sleep) -> None:
    """The result, posted again while the Api cannot be reached: it is applied once."""
    wait = pace.backoff_seconds
    for attempt in range(1, pace.report_attempts + 1):
        try:
            await client.report(job, result)
            return
        except httpx.HTTPError as failure:
            if attempt == pace.report_attempts:
                logger.error("%s: the result could not be reported (%s): the lease will run out and the job "
                             "be read again", _named(job), failure)
                return
            logger.warning("%s: the result could not be reported (%s): again in %g s", _named(job), failure, wait)
            await sleep(wait)
            wait = min(wait * 2, pace.backoff_max_seconds)


def _progress(client: ApiClient, job: ClaimedJob, meter: LoadMeter) -> Callable[[int], Awaitable[None]]:
    async def report(loads_done: int) -> None:
        try:
            await client.progress(job, loads_done=loads_done, average_load_seconds=meter.average)
        except httpx.HTTPError as failure:
            logger.warning("%s: progress could not be reported (%s)", _named(job), failure)
    return report


def _named(job: ClaimedJob) -> str:
    return f"{job.kind.value.lower()} job {job.job_id}"


# —————————————————————— LOADS ——————————————————————


class LoadMeter:
    """How long a page load takes, measured over the worker's whole run."""

    def __init__(self, clock: Callable[[], float]):
        self.clock = clock
        self.loads, self.seconds = 0, 0.0

    def add(self, seconds: float) -> None:
        self.loads += 1
        self.seconds += seconds

    @property
    def average(self) -> float:
        return self.seconds / self.loads if self.loads else 0.0


class CountingContext:
    """The browser context a job's readers use: every page it opens is a load, timed from its
    opening to its closing, and reported when it closes."""

    def __init__(self, context, meter: LoadMeter, on_load: Callable[[int], Awaitable[None]]):
        self._context, self._meter, self._on_load = context, meter, on_load
        self.loads = 0

    async def new_page(self):
        return _CountedPage(await self._context.new_page(), self, self._meter.clock())

    async def _closed(self, opened_at: float) -> None:
        self._meter.add(self._meter.clock() - opened_at)
        self.loads += 1
        await self._on_load(self.loads)


class _CountedPage:
    def __init__(self, page, counter: CountingContext, opened_at: float):
        self._page, self._counter, self._opened_at = page, counter, opened_at

    def __getattr__(self, name: str):
        return getattr(self._page, name)

    async def close(self) -> None:
        await self._page.close()
        await self._counter._closed(self._opened_at)
