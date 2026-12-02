"""The Api client, against a fake Api: httpx's MockTransport answers what each test says."""

import json
from decimal import Decimal
from pathlib import Path
from uuid import UUID

import httpx
import pytest

from scraper.api.client import ApiClient, LeaseLost
from scraper.api.contract import ClaimedJob, JobKind, Result, SessionState

CONTRACTS = Path(__file__).resolve().parents[4] / "contracts"
SEARCH_CLAIM = (CONTRACTS / "claim.response.search.json").read_text(encoding="utf-8")


class FakeApi:
    """Answers every request with the next answer given, and keeps the requests."""

    def __init__(self, *answers: httpx.Response):
        self.answers = list(answers)
        self.requests: list[httpx.Request] = []

    def __call__(self, request: httpx.Request) -> httpx.Response:
        self.requests.append(request)
        return self.answers.pop(0)

    def client(self, token: str = "worker-token") -> ApiClient:
        return ApiClient("https://api.test", token, transport=httpx.MockTransport(self))

    def body(self, index: int = 0) -> dict:
        return json.loads(self.requests[index].content, parse_float=Decimal)


def claimed() -> ClaimedJob:
    return ClaimedJob.from_json(json.loads(SEARCH_CLAIM, parse_float=Decimal))


async def test_claim_hands_the_job_the_api_gave():
    api = FakeApi(httpx.Response(200, text=SEARCH_CLAIM))

    job = await api.client().claim()

    assert (job.kind, job.query.destination) == (JobKind.SEARCH, "LIM")
    assert (api.requests[0].method, api.requests[0].url.path) == ("POST", "/worker/jobs/claim")
    assert api.body() == {"contract": 1}


async def test_claim_when_the_api_has_nothing_is_none():
    api = FakeApi(httpx.Response(204))

    assert await api.client().claim() is None


async def test_every_call_presents_the_worker_token():
    job = claimed()
    api = FakeApi(httpx.Response(204), httpx.Response(204), httpx.Response(204), httpx.Response(204))
    client = api.client(token="s3cret")

    await client.claim()
    await client.progress(job, loads_done=1, average_load_seconds=12.4)
    await client.report(job, Result.page_read(job.lease_id, []))
    await client.report_session(SessionState.ALIVE)

    assert [request.headers["Authorization"] for request in api.requests] == ["Bearer s3cret"] * 4


async def test_a_claim_in_another_contract_version_is_refused():
    api = FakeApi(httpx.Response(200, text=SEARCH_CLAIM.replace('"contract": 1', '"contract": 2')))

    with pytest.raises(ValueError, match="contract"):
        await api.client().claim()


async def test_progress_names_the_job_and_its_lease():
    job = claimed()
    api = FakeApi(httpx.Response(204))

    await api.client().progress(job, loads_done=2, average_load_seconds=11.5)

    assert api.requests[0].url.path == f"/worker/jobs/{job.job_id}/progress"
    assert api.body() == {"contract": 1, "leaseId": str(job.lease_id), "loadsDone": 2, "averageLoadSeconds": Decimal("11.5")}


async def test_report_posts_the_result_of_the_job():
    job = claimed()
    api = FakeApi(httpx.Response(204))

    await api.client().report(job, Result.failed(job.lease_id, "page did not load"))

    assert api.requests[0].url.path == f"/worker/jobs/{job.job_id}/result"
    assert api.body() == {
        "contract": 1, "leaseId": str(job.lease_id), "status": "Failed",
        "reason": "page did not load", "sightings": None, "tickets": None,
    }


@pytest.mark.parametrize("call", ["progress", "report"])
async def test_a_lease_taken_back_is_lost(call):
    # 409: the lease ran out and the job was claimed again; this worker must drop it.
    job = claimed()
    api = FakeApi(httpx.Response(409))
    client = api.client()

    with pytest.raises(LeaseLost):
        if call == "progress":
            await client.progress(job, loads_done=1, average_load_seconds=12.0)
        else:
            await client.report(job, Result.page_read(job.lease_id, []))


async def test_an_api_error_is_raised_not_swallowed():
    # A refused result (400) or a broken Api (500) is never taken for a delivered one.
    job = claimed()
    api = FakeApi(httpx.Response(400, json={"title": "Result refused"}))

    with pytest.raises(httpx.HTTPStatusError):
        await api.client().report(job, Result.page_read(job.lease_id, []))


async def test_a_claim_the_api_refuses_is_raised():
    api = FakeApi(httpx.Response(403))

    with pytest.raises(httpx.HTTPStatusError):
        await api.client().claim()


async def test_report_session_says_the_state():
    api = FakeApi(httpx.Response(204))

    await api.client().report_session(SessionState.EXPIRED)

    assert (api.requests[0].url.path, api.body()) == ("/worker/session", {"contract": 1, "state": "Expired"})


async def test_the_lease_comes_from_the_claim():
    job = claimed()

    assert job.lease_id == UUID("7c2d9e14-5a6b-4c8d-b1e2-3f4a5b6c7d8e")
