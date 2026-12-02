"""The worker's side of the Api: it only ever calls out, with the worker token."""

from decimal import Decimal
from typing import Any, Self

import httpx

from scraper.api.contract import (
    ClaimedJob,
    Progress,
    Result,
    SessionReport,
    SessionState,
    claim_request,
    to_wire,
)


class LeaseLost(Exception):
    """The lease ran out and the job was claimed again (409): this worker must drop the job."""


class ApiClient:
    """Claims jobs, reports progress and results, and the state of the Google session.

    A claim may wait on the Api for a while (long poll: the Api's Jobs:ClaimWait, 25 s by
    default), hence a read timeout longer than that.
    """

    def __init__(self, base_url: str, token: str, *, transport: httpx.AsyncBaseTransport | None = None,
                 claim_wait: float = 60.0) -> None:
        self._http = httpx.AsyncClient(
            base_url=base_url,
            headers={"Authorization": f"Bearer {token}", "Content-Type": "application/json"},
            transport=transport,
            timeout=httpx.Timeout(30.0, read=claim_wait))

    async def __aenter__(self) -> Self:
        return self

    async def __aexit__(self, *_: object) -> None:
        await self.aclose()

    async def aclose(self) -> None:
        await self._http.aclose()

    async def claim(self) -> ClaimedJob | None:
        """The next job; None when there is nothing to do now (the queue is empty, or the Api halts the worker)."""
        response = await self._http.post("/worker/jobs/claim", content=to_wire(claim_request()))
        if response.status_code == httpx.codes.NO_CONTENT:
            return None
        response.raise_for_status()
        return ClaimedJob.from_json(response.json(parse_float=Decimal))

    async def progress(self, job: ClaimedJob, *, loads_done: int, average_load_seconds: float) -> None:
        """Still on it: the lease runs again from now."""
        await self._post_about(job, "progress", Progress(job.lease_id, loads_done, average_load_seconds).to_json())

    async def report(self, job: ClaimedJob, result: Result) -> None:
        """The result of the job. Posted again after a network cut, it is applied once."""
        await self._post_about(job, "result", result.to_json())

    async def report_session(self, state: SessionState) -> None:
        response = await self._http.post("/worker/session", content=to_wire(SessionReport(state).to_json()))
        response.raise_for_status()

    async def _post_about(self, job: ClaimedJob, route: str, message: dict[str, Any]) -> None:
        response = await self._http.post(f"/worker/jobs/{job.job_id}/{route}", content=to_wire(message))
        if response.status_code == httpx.codes.CONFLICT:
            raise LeaseLost(f"job {job.job_id}: its lease was taken back")
        response.raise_for_status()
