"""The samples in contracts/ are the specification both sides read: the Api's tests read the
same files. Each one must read into its message and be written back identical."""

import dataclasses
import json
from datetime import UTC, datetime, timedelta
from decimal import Decimal
from pathlib import Path
from uuid import UUID

import pytest

from scraper.api.contract import (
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

CONTRACTS = Path(__file__).resolve().parents[4] / "contracts"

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
    assert job.sighting.price == Money(Decimal(834), "EUR")
    outbound = job.sighting.journeys[0].segments[0]
    assert (outbound.designator, outbound.codeshares, outbound.origin) == ("AF480", ("KL2480",), "CDG")
    assert outbound.departure_local == datetime(2027, 12, 1, 23, 25)
    assert outbound.departure_local.tzinfo is None
    assert outbound.announced_duration == timedelta(hours=12, minutes=15)


def test_a_verify_claim_carries_the_query_of_the_page_its_price_was_read_on():
    # The sighting says the way out only: the returns and the panel need the way back's date.
    job = ClaimedJob.from_json(sample("claim.response.verify.json"))

    assert (job.query.origin, job.query.destination, job.query.trip_type) == ("CDG", "LIM", "RoundTrip")
    assert (str(job.query.departure_from), str(job.query.return_from)) == ("2027-12-01", "2027-12-20")


def test_a_self_transfer_is_read_and_written_back():
    # Google's own assembly of several tickets: the Api leaves it out, the worker only says it.
    result = sample("result.search.done.json")
    result["sightings"][1]["selfTransfer"] = True

    read = Result.from_json(result)

    assert [sighting.self_transfer for sighting in read.sightings] == [False, True]
    assert written(read.to_json()) == result


def test_a_sighting_without_its_self_transfer_mark_is_refused():
    # Absent, it would read as a single ticket: the Api would verify Google's assembly.
    result = sample("result.search.done.json")
    del result["sightings"][0]["selfTransfer"]

    with pytest.raises(KeyError, match="selfTransfer"):
        Result.from_json(result)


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
    # .NET writes ticks, seven decimals; Python keeps six.
    result = sample("result.verify.done.json")
    result["tickets"][0]["observedAt"] = "2026-11-30T14:02:11.1234567+00:00"

    read = Result.from_json(result)

    assert read.tickets[0].observed_at.microsecond == 123456


def test_a_verify_claim_shows_the_way_out_alone():
    # A results page shows the way out, priced for the round trip: the panel finds the way back.
    job = ClaimedJob.from_json(sample("claim.response.verify.json"))

    assert len(job.sighting.journeys) == 1


def test_the_operator_google_names_is_read_and_written_back():
    result = Result.from_json(sample("result.search.done.json"))

    assert result.sightings[1].journeys[0].segments[0].operated_by == "Iberia Express"
    assert result.sightings[0].journeys[0].segments[0].operated_by is None


@pytest.mark.parametrize("clock", ["2027-12-01T23:25:00+01:00", "2027-12-01T22:25:00Z"])
def test_a_segment_time_with_an_offset_is_refused(clock):
    # The worker knows no time zone: an instant taken for a clock would be hours off.
    job = sample("claim.response.verify.json")
    job["sighting"]["journeys"][0]["segments"][0]["departureLocal"] = clock

    with pytest.raises(ValueError, match="offset"):
        ClaimedJob.from_json(job)


def test_a_segment_built_with_an_aware_time_is_not_written():
    job = ClaimedJob.from_json(sample("claim.response.verify.json"))
    segment = job.sighting.journeys[0].segments[0]
    aware = dataclasses.replace(segment, departure_local=segment.departure_local.replace(tzinfo=UTC))

    with pytest.raises(ValueError, match="offset"):
        aware.to_json()
