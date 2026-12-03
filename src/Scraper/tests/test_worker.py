"""The worker's loop, without the Api, a browser nor Google: a fake client scripted with the claims
it answers, fake readers that open and close pages (each a load that takes LOAD seconds), and a
clock that only moves when the loop waits or a page loads."""

import json
import logging
from dataclasses import replace
from decimal import Decimal
from itertools import pairwise
from pathlib import Path

import httpx
import pytest

from scraper.api.client import LeaseLost
from scraper.api.contract import (
    ClaimedJob,
    Journey,
    Money,
    ResultStatus,
    SessionState,
    Sighting,
)
from scraper.booking.panel_reader import PoorTemplate
from scraper.booking.returns import ChosenReturn
from scraper.google.session import SessionCheckFailed
from scraper.results.page import PageNotReadable
from scraper.results.reader import DegradedRegime
from scraper.results.url import QueryNotReadable
from scraper.worker import Pace, Readers, serve

CONTRACTS = Path(__file__).resolve().parents[3] / "contracts"
LOAD = 4.0
PACE = Pace(keepalive_seconds=3600, recheck_seconds=60, idle_seconds=5, backoff_seconds=5, backoff_max_seconds=20,
            report_attempts=3)


def sample(name: str) -> ClaimedJob:
    return ClaimedJob.from_json(json.loads((CONTRACTS / name).read_text(encoding="utf-8"), parse_float=Decimal))


SEARCH, VERIFY = sample("claim.response.search.json"), sample("claim.response.verify.json")
SHOWN = Sighting(VERIFY.sighting.journeys, Money(Decimal(834), "EUR"))
WAY_BACK = Journey(tuple(replace(s, designator='AF481', origin=s.destination, destination=s.origin)
                         for s in VERIFY.sighting.journeys[0].segments))
"""A way back unlike the way out: a reader handed the wrong one must be seen."""
TICKET = object()


class Clock:
    def __init__(self):
        self.now = 0.0
        self.slept: list[float] = []

    def __call__(self) -> float:
        return self.now

    async def sleep(self, seconds: float) -> None:
        self.slept.append(seconds)
        self.now += seconds


class Page:
    def __init__(self, clock: Clock):
        self.clock = clock

    async def close(self) -> None:
        self.clock.now += LOAD


class Context:
    def __init__(self, clock: Clock):
        self.clock = clock
        self.opened = 0

    async def new_page(self):
        self.opened += 1
        return Page(self.clock)


class FakeClient:
    """Answers each claim with the next one scripted (a job, None, or an exception to raise), and keeps
    everything it is told. `fails` scripts exceptions for the other calls, by name."""

    def __init__(self, clock: Clock, *claims, fails: dict | None = None):
        self.clock, self.claims, self.fails = clock, list(claims), {k: list(v) for k, v in (fails or {}).items()}
        self.calls: list[tuple] = []

    def _maybe_fail(self, name: str) -> None:
        if self.fails.get(name):
            failure = self.fails[name].pop(0)
            if failure is not None:
                raise failure

    async def claim(self):
        self.calls.append(("claim", self.clock.now))
        answer = self.claims.pop(0)
        if isinstance(answer, Exception):
            raise answer
        return answer

    async def progress(self, job, *, loads_done, average_load_seconds):
        self.calls.append(("progress", job.job_id, loads_done, average_load_seconds))
        self._maybe_fail("progress")

    async def report(self, job, result):
        self.calls.append(("report", job.job_id, result))
        self._maybe_fail("report")

    async def report_session(self, state):
        self.calls.append(("session", state, self.clock.now))
        self._maybe_fail("session")

    def named(self, name: str) -> list[tuple]:
        return [call for call in self.calls if call[0] == name]

    def results(self) -> list:
        return [call[2] for call in self.named("report")]


class FakeReaders:
    """Each reader loads `pages` pages, then answers or raises what it is given."""

    def __init__(self, clock: Clock, *, sightings=(), chosen=None, tickets=(), raises=None, sessions=(SessionState.ALIVE,)):
        self.clock, self.sightings, self.chosen, self.tickets = clock, list(sightings), chosen, list(tickets)
        self.raises, self.sessions = raises or {}, list(sessions)
        self.calls: list[tuple] = []

    async def _load(self, context, pages: int) -> None:
        for _ in range(pages):
            page = await context.new_page()
            await page.close()

    async def read_results(self, context, query, currency):
        self.calls.append(("read_results", query, currency))
        await self._load(context, 1)
        if "read_results" in self.raises:
            raise self.raises["read_results"]
        return self.sightings

    async def choose_return(self, context, query, sighting, currency):
        self.calls.append(("choose_return", query, sighting, currency))
        await self._load(context, 1)
        if "choose_return" in self.raises:
            raise self.raises["choose_return"]
        return self.chosen

    async def read_panel(self, context, query, outbound, inbound, currency):
        self.calls.append(("read_panel", query, outbound, inbound, currency))
        await self._load(context, 2)
        if "read_panel" in self.raises:
            raise self.raises["read_panel"]
        return self.tickets

    async def check_session(self, context):
        self.calls.append(("check_session", self.clock.now))
        state = self.sessions.pop(0) if len(self.sessions) > 1 else self.sessions[0]
        if isinstance(state, Exception):
            raise state
        return state

    def readers(self) -> Readers:
        return Readers(self.read_results, self.choose_return, self.read_panel, self.check_session)

    def named(self, name: str) -> list[tuple]:
        return [call for call in self.calls if call[0] == name]


@pytest.fixture
def clock():
    return Clock()


async def serve_until_claims_are_spent(client: FakeClient, readers: FakeReaders, clock: Clock, *, horizon: float = 10_000):
    await serve(client, Context(clock), readers.readers(), pace=PACE, clock=clock, sleep=clock.sleep,
                running=lambda: bool(client.claims) and clock.now < horizon)


# —————————————————————— WHAT A JOB GIVES ——————————————————————


async def test_a_search_is_read_and_its_sightings_reported_done(clock):
    client, readers = FakeClient(clock, SEARCH), FakeReaders(clock, sightings=[SHOWN])

    await serve_until_claims_are_spent(client, readers, clock)

    [result] = client.results()
    assert (result.status, result.sightings, result.lease_id) == (ResultStatus.DONE, (SHOWN,), SEARCH.lease_id)
    assert readers.named("read_results") == [("read_results", SEARCH.query, "EUR")]


async def test_a_search_without_flight_is_done_with_an_empty_list(clock):
    client = FakeClient(clock, SEARCH)

    await serve_until_claims_are_spent(client, FakeReaders(clock, sightings=[]), clock)

    [result] = client.results()
    assert (result.status, result.sightings) == (ResultStatus.DONE, ())


async def test_a_verification_chooses_the_return_then_reads_the_panel_of_both_ways(clock):
    client = FakeClient(clock, VERIFY)
    readers = FakeReaders(clock, chosen=ChosenReturn(WAY_BACK, Money(Decimal(834), "EUR")), tickets=[TICKET])

    await serve_until_claims_are_spent(client, readers, clock)

    assert readers.named("choose_return") == [("choose_return", VERIFY.query, VERIFY.sighting, "EUR")]
    assert readers.named("read_panel") == [("read_panel", VERIFY.query, VERIFY.sighting.journeys[0], WAY_BACK, "EUR")]
    [result] = client.results()
    assert (result.status, result.tickets) == (ResultStatus.DONE, (TICKET,))


async def test_a_verification_without_a_single_ticket_return_is_done_without_tickets(clock):
    client, readers = FakeClient(clock, VERIFY), FakeReaders(clock, chosen=None)

    await serve_until_claims_are_spent(client, readers, clock)

    [result] = client.results()
    assert (result.status, result.tickets) == (ResultStatus.DONE, ())
    assert readers.named("read_panel") == []


@pytest.mark.parametrize(("reader", "failure", "reason"), [
    ("read_results", PageNotReadable("no result row"), "PageNotReadable: no result row"),
    ("read_panel", PoorTemplate("the poorer panel at each of 3 loads"), "PoorTemplate: the poorer panel at each of 3 loads"),
    ("choose_return", QueryNotReadable("a OneWay has no return to choose"), "QueryNotReadable: a OneWay has no return to choose"),
])
async def test_a_page_that_could_not_be_measured_is_failed_with_its_reason(clock, reader, failure, reason):
    job = SEARCH if reader == "read_results" else VERIFY
    client = FakeClient(clock, job)
    readers = FakeReaders(clock, chosen=ChosenReturn(WAY_BACK, Money(Decimal(834), "EUR")), raises={reader: failure})

    await serve_until_claims_are_spent(client, readers, clock)

    [result] = client.results()
    assert (result.status, result.reason) == (ResultStatus.FAILED, reason)


async def test_the_captcha_is_reported_degraded(clock):
    client = FakeClient(clock, SEARCH)

    await serve_until_claims_are_spent(client, FakeReaders(clock, raises={"read_results": DegradedRegime("captcha")}), clock)

    [result] = client.results()
    assert (result.status, result.reason) == (ResultStatus.DEGRADED, "captcha")


async def test_a_bug_in_a_reader_is_failed_logged_and_the_next_job_served(clock, caplog):
    client = FakeClient(clock, SEARCH, SEARCH)
    readers = FakeReaders(clock, raises={"read_results": KeyError("price")})

    with caplog.at_level(logging.ERROR, logger="scraper.worker"):
        await serve_until_claims_are_spent(client, readers, clock)

    assert [(r.status, r.reason) for r in client.results()] == [(ResultStatus.FAILED, "unexpected KeyError: 'price'")] * 2
    assert "failed unexpectedly" in caplog.text and "Traceback" in caplog.text


# —————————————————————— THE SESSION ——————————————————————


async def test_an_expired_session_at_start_is_reported_and_nothing_is_claimed(clock):
    client = FakeClient(clock, SEARCH)
    readers = FakeReaders(clock, sessions=(SessionState.EXPIRED,))

    await serve_until_claims_are_spent(client, readers, clock, horizon=3 * 3600)

    assert client.named("claim") == []
    assert [call[1] for call in client.named("session")] == [SessionState.EXPIRED] * 3
    assert [call[1] for call in readers.named("check_session")] == [0.0, 3600.0, 7200.0]


async def test_a_session_alive_again_at_the_next_check_is_served(clock):
    client = FakeClient(clock, SEARCH)
    readers = FakeReaders(clock, sessions=(SessionState.EXPIRED, SessionState.ALIVE))

    await serve_until_claims_are_spent(client, readers, clock)

    assert [call[1] for call in client.named("claim")] == [3600.0]
    assert [call[1] for call in client.named("session")] == [SessionState.EXPIRED, SessionState.ALIVE]


async def test_a_check_that_learnt_nothing_is_tried_again_soon_and_nothing_claimed_meanwhile(clock):
    client = FakeClient(clock, SEARCH)
    readers = FakeReaders(clock, sessions=(SessionCheckFailed("timeout"), SessionState.ALIVE))

    await serve_until_claims_are_spent(client, readers, clock)

    assert [call[1] for call in readers.named("check_session")] == [0.0, 60.0]
    assert [call[1] for call in client.named("session")] == [SessionState.ALIVE]
    assert [call[1] for call in client.named("claim")] == [60.0]


async def test_the_session_is_checked_again_between_jobs_once_the_interval_is_over(clock):
    # Idle answers of 5 s bring the clock to the hour; the check comes before the next claim.
    client = FakeClient(clock, *[None] * 720, SEARCH)

    await serve_until_claims_are_spent(client, (readers := FakeReaders(clock)), clock)

    assert [call[1] for call in readers.named("check_session")] == [0.0, 3600.0]
    assert client.named("claim")[-1][1] == 3600.0


async def test_the_session_is_never_checked_during_a_job(clock):
    # The job's loads run past the hour: the check waits for the job to end.
    client = FakeClient(clock, *[None] * 719, VERIFY, None)
    readers = FakeReaders(clock, chosen=ChosenReturn(WAY_BACK, Money(Decimal(834), "EUR")), tickets=[TICKET])

    await serve_until_claims_are_spent(client, readers, clock)

    checks = [call[1] for call in readers.named("check_session")]
    assert checks == [0.0, 3595.0 + 3 * LOAD]


async def test_a_session_state_that_could_not_be_reported_does_not_stop_the_worker(clock):
    client = FakeClient(clock, SEARCH, fails={"session": [httpx.ConnectError("down")]})

    await serve_until_claims_are_spent(client, FakeReaders(clock), clock)

    assert len(client.results()) == 1


# —————————————————————— PROGRESS ——————————————————————


async def test_every_load_reports_progress_with_the_mean_load_time(clock):
    # The returns page, then two loads of the panel: the mean is over the worker's whole run.
    client = FakeClient(clock, VERIFY)
    readers = FakeReaders(clock, chosen=ChosenReturn(WAY_BACK, Money(Decimal(834), "EUR")), tickets=[TICKET])

    await serve_until_claims_are_spent(client, readers, clock)

    assert client.named("progress") == [("progress", VERIFY.job_id, n, LOAD) for n in (1, 2, 3)]


async def test_the_loads_are_counted_per_job_and_timed_over_the_run(clock):
    client = FakeClient(clock, SEARCH, SEARCH)

    await serve_until_claims_are_spent(client, FakeReaders(clock), clock)

    assert [call[2] for call in client.named("progress")] == [1, 1]


async def test_a_lease_lost_while_reading_drops_the_job_and_the_next_is_served(clock, caplog):
    client = FakeClient(clock, SEARCH, SEARCH, fails={"progress": [LeaseLost("taken back"), None]})

    with caplog.at_level(logging.WARNING, logger="scraper.worker"):
        await serve_until_claims_are_spent(client, FakeReaders(clock), clock)

    assert len(client.results()) == 1
    assert "dropped, taken back" in caplog.text


async def test_progress_that_could_not_be_reported_does_not_stop_the_job(clock):
    client = FakeClient(clock, SEARCH, fails={"progress": [httpx.ConnectError("down")]})

    await serve_until_claims_are_spent(client, FakeReaders(clock, sightings=[SHOWN]), clock)

    [result] = client.results()
    assert (result.status, result.sightings) == (ResultStatus.DONE, (SHOWN,))


# —————————————————————— THE API ——————————————————————


async def test_nothing_to_do_waits_a_little_before_claiming_again(clock):
    client = FakeClient(clock, None, SEARCH)

    await serve_until_claims_are_spent(client, FakeReaders(clock), clock)

    assert [call[1] for call in client.named("claim")] == [0.0, 5.0]


async def test_an_api_out_of_reach_is_claimed_again_later_and_later_and_from_the_start_once_back(clock):
    # Four failures (5, 10, 20, 20 s), a job served, then a failure again: back to 5 s.
    down = httpx.ConnectError("down")
    client = FakeClient(clock, down, down, down, down, SEARCH, down, SEARCH)

    await serve_until_claims_are_spent(client, FakeReaders(clock), clock)

    claims = [call[1] for call in client.named("claim")]
    assert [b - a for a, b in pairwise(claims)][:4] == [5.0, 10.0, 20.0, 20.0]
    assert clock.slept == [5.0, 10.0, 20.0, 20.0, 5.0]


async def test_a_result_not_delivered_is_posted_again(clock):
    client = FakeClient(clock, SEARCH, fails={"report": [httpx.ConnectError("down"), None]})

    await serve_until_claims_are_spent(client, FakeReaders(clock), clock)

    assert len(client.named("report")) == 2


async def test_a_result_never_delivered_is_given_up_and_the_next_job_served(clock, caplog):
    down = httpx.ConnectError("down")
    client = FakeClient(clock, SEARCH, SEARCH, fails={"report": [down, down, down, None]})

    with caplog.at_level(logging.ERROR, logger="scraper.worker"):
        await serve_until_claims_are_spent(client, FakeReaders(clock), clock)

    assert len(client.named("report")) == 4
    assert "the lease will run out" in caplog.text


async def test_a_lease_lost_when_reporting_is_dropped_and_the_next_job_served(clock):
    client = FakeClient(clock, SEARCH, SEARCH, fails={"report": [LeaseLost("taken back"), None]})

    await serve_until_claims_are_spent(client, FakeReaders(clock), clock)

    assert len(client.named("report")) == 2
