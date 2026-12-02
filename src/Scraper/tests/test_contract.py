"""The samples in contracts/ are the specification both sides read: the Api's tests read the
same files. Each one must read into its message and be written back identical."""

import json
from datetime import UTC, datetime, timedelta
from decimal import Decimal
from pathlib import Path
from uuid import UUID

import pytest
from scraper.contract import (
    CONTRACT,
    ClaimedJob,
    JobKind,
    Money,
    Progress,
    Result,
    ResultStatus,
    SessionReport,
    SessionState,
    claim_request,
    format_duration,
    parse_duration,
    to_wire,
)

CONTRACTS = Path(__file__).resolve().parents[3] / "contracts"

KNOWN = {
    "claim.request.json": None,
    "claim.response.search.json": ClaimedJob,
    "claim.response.verify.json": ClaimedJob,
    "progress.request.json": Progress,
    "result.search.done.json": Result,
    "result.search.empty.json": Result,
    "result.verify.done.json": Result,
    "result.failed.json": Result,
    "result.degraded.json": Result,
    "session.request.json": SessionReport,
}


def sample(name: str) -> dict:
    return json.loads((CONTRACTS / name).read_text(encoding="utf-8"), parse_float=Decimal)


def written(message: dict) -> dict:
    """Through the wire and back: what the Api would read."""
    return json.loads(to_wire(message), parse_float=Decimal)


def test_every_sample_is_read_by_these_tests():
    # A sample no test reads is a promise no one keeps.
    assert {path.name for path in CONTRACTS.glob("*.json")} == set(KNOWN)


@pytest.mark.parametrize("name", [name for name, kind in KNOWN.items() if kind is not None])
def test_a_sample_read_and_written_again_is_the_same_document(name):
    # An unknown or misspelt key is not read: it shows by its absence on the way back.
    message = KNOWN[name].from_json(sample(name))

    assert written(message.to_json()) == sample(name)


def test_the_claim_request_is_the_sample():
    assert written(claim_request()) == sample("claim.request.json")


def test_a_search_claim_carries_the_query_to_read():
    job = ClaimedJob.from_json(sample("claim.response.search.json"))

    assert job.kind is JobKind.SEARCH
    assert job.job_id == UUID("0f8e6a52-3c1b-4d2e-9a47-6b1f2c3d4e5f")
    assert (job.query.origin, job.query.destination) == ("CDG", "LIM")
    assert (str(job.query.departure_from), str(job.query.return_from)) == ("2027-12-01", "2027-12-20")
    assert job.currency == "EUR"
    assert job.sighting is None


def test_a_verify_claim_carries_the_sighting_to_check():
    job = ClaimedJob.from_json(sample("claim.response.verify.json"))

    assert job.kind is JobKind.VERIFY
    assert job.sighting.price == Money(Decimal("834"), "EUR")
    outbound = job.sighting.journeys[0].segments[0]
    assert (outbound.designator, outbound.codeshares, outbound.origin) == ("AF480", ("KL2480",), "CDG")
    assert outbound.departure_at == datetime(2027, 12, 1, 22, 25, tzinfo=UTC)
    assert outbound.announced_duration == timedelta(hours=12, minutes=15)
    assert job.query is None


def test_an_empty_search_says_no_flight_with_an_empty_list():
    result = Result.from_json(sample("result.search.empty.json"))

    assert (result.status, result.sightings, result.tickets) == (ResultStatus.DONE, (), None)


@pytest.mark.parametrize("name", ["claim.response.search.json", "progress.request.json", "result.failed.json", "session.request.json"])
def test_a_message_in_another_contract_version_is_refused(name):
    # A worker left on an older image must not read a message it does not speak.
    message = sample(name) | {"contract": CONTRACT + 1}

    with pytest.raises(ValueError, match="contract"):
        KNOWN[name].from_json(message)


def test_every_message_written_says_its_version():
    lease = UUID("7c2d9e14-5a6b-4c8d-b1e2-3f4a5b6c7d8e")
    messages = [
        claim_request(),
        Progress(lease, loads_done=1, average_load_seconds=12.4).to_json(),
        Result.failed(lease, "page did not load").to_json(),
        SessionReport(SessionState.EXPIRED).to_json(),
    ]

    assert [message["contract"] for message in messages] == [1, 1, 1, 1]


# —————————————————————— WHAT A RESULT MAY SAY ——————————————————————

LEASE = UUID("7c2d9e14-5a6b-4c8d-b1e2-3f4a5b6c7d8e")


def test_a_done_result_without_a_list_cannot_be_built():
    # A missing list would read as "no flight": the Api refuses it, the worker never sends it.
    with pytest.raises(ValueError):
        Result(LEASE, ResultStatus.DONE)


def test_a_done_result_with_both_lists_cannot_be_built():
    with pytest.raises(ValueError):
        Result(LEASE, ResultStatus.DONE, sightings=(), tickets=())


def test_a_failed_result_without_a_reason_cannot_be_built():
    with pytest.raises(ValueError):
        Result(LEASE, ResultStatus.FAILED, reason="  ")


def test_a_failed_result_with_a_list_cannot_be_built():
    # Could not measure, and yet measured: one of the two is a lie.
    with pytest.raises(ValueError):
        Result(LEASE, ResultStatus.FAILED, reason="page did not load", sightings=())


def test_the_shortcuts_build_what_they_say():
    assert Result.page_read(LEASE, []).to_json()["sightings"] == []
    assert Result.panel_read(LEASE, []).to_json()["tickets"] == []
    assert Result.degraded(LEASE, "0 sellers").to_json()["status"] == "Degraded"


# —————————————————————— .NET FORMATS ——————————————————————


@pytest.mark.parametrize(
    ("text", "duration"),
    [
        ("12:15:00", timedelta(hours=12, minutes=15)),
        ("1.02:00:00", timedelta(days=1, hours=2)),
        ("00:00:30.5000000", timedelta(seconds=30, milliseconds=500)),
    ],
)
def test_a_dotnet_duration_reads_and_writes_back_the_same(text, duration):
    assert parse_duration(text) == duration
    assert format_duration(duration) == text


def test_an_instant_with_seven_decimals_from_dotnet_is_read():
    # .NET writes ticks, seven decimals; Python reads six at most.
    job = sample("claim.response.verify.json")
    job["sighting"]["journeys"][0]["segments"][0]["departureAt"] = "2027-12-01T23:25:00.1234567+01:00"

    read = ClaimedJob.from_json(job)

    assert read.sighting.journeys[0].segments[0].departure_at.microsecond == 123456
