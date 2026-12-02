"""The messages between the Api and the worker, version 1, as the samples in contracts/ show them.

JSON keys are camelCase and enums are written by name ("Search", "Done"), the shape the Api
writes. Instants carry their airport's offset; durations use the .NET form "d.hh:mm:ss".
"""

import json
import re
from dataclasses import dataclass
from datetime import date, datetime, time, timedelta
from decimal import Decimal
from enum import StrEnum
from typing import Any, Self
from uuid import UUID

CONTRACT = 1
"""Every message carries it: a worker left on an older image is refused before it takes a job."""


def _checked(message: dict[str, Any]) -> dict[str, Any]:
    if message.get("contract") != CONTRACT:
        raise ValueError(f"contract {message.get('contract')!r} is not spoken here; this worker speaks {CONTRACT}")
    return message


def claim_request() -> dict[str, Any]:
    return {"contract": CONTRACT}


class JobKind(StrEnum):
    SEARCH = "Search"
    """Read a results page."""
    VERIFY = "Verify"
    """Read the booking panel of one sighting."""


class ResultStatus(StrEnum):
    DONE = "Done"
    """Read; an empty list means Google has no flight."""
    FAILED = "Failed"
    """Could not measure: page not loaded, layout unreadable."""
    DEGRADED = "Degraded"
    """Google served its degraded regime: the Api stops everything for a while."""


class SessionState(StrEnum):
    ALIVE = "Alive"
    EXPIRED = "Expired"


# —————————————————————— .NET FORMATS ——————————————————————

_DURATION = re.compile(r"^(?:(?P<days>\d+)\.)?(?P<hours>\d{2}):(?P<minutes>\d{2}):(?P<seconds>\d{2})(?:\.(?P<fraction>\d{1,7}))?$")


def parse_duration(text: str) -> timedelta:
    """A .NET TimeSpan: "12:15:00", "1.02:00:00", "00:00:30.5000000"."""
    match = _DURATION.match(text)
    if match is None:
        raise ValueError(f"not a duration: {text!r}")
    fraction = (match["fraction"] or "").ljust(7, "0")
    return timedelta(
        days=int(match["days"] or 0), hours=int(match["hours"]), minutes=int(match["minutes"]),
        seconds=int(match["seconds"]), microseconds=int(fraction) // 10)


def format_duration(duration: timedelta) -> str:
    """The form .NET writes and reads back: days only when there are some, ticks only when there are some."""
    hours, rest = divmod(duration.seconds, 3600)
    minutes, seconds = divmod(rest, 60)
    text = f"{hours:02}:{minutes:02}:{seconds:02}"
    if duration.days:
        text = f"{duration.days}.{text}"
    if duration.microseconds:
        text += f".{duration.microseconds * 10:07}"
    return text


def parse_instant(text: str) -> datetime:
    """An instant with its offset. .NET writes up to seven decimals: Python 3.14 reads them, keeping six."""
    return datetime.fromisoformat(text)


def parse_local(text: str) -> datetime:
    """An airport's clock, without offset: "2027-12-01T23:25:00". An offset is refused, never dropped:
    the worker knows no time zone, and an instant read as a clock would be hours off."""
    local = datetime.fromisoformat(text)
    if local.tzinfo is not None:
        raise ValueError(f"{text!r} carries an offset: a segment's times are its airports' own clocks")
    return local


def format_local(local: datetime) -> str:
    """The clock as the Api reads it; an aware datetime is a mistake of the reader, refused here too."""
    if local.tzinfo is not None:
        raise ValueError(f"{local!r} carries an offset: a segment's times are its airports' own clocks")
    return local.isoformat()


def _number(value: Decimal) -> int | float:
    """A JSON number as the Api wrote it: 834, not 834.0."""
    return int(value) if value == value.to_integral_value() else float(value)


def to_wire(message: dict[str, Any]) -> bytes:
    """A message as it goes on the wire: decimals as JSON numbers, 834 stays 834, 801.5 stays 801.5."""
    def number(value: Any) -> Any:
        if isinstance(value, Decimal):
            return _number(value)
        raise TypeError(f"not JSON: {value!r}")
    return json.dumps(message, default=number).encode()


def _optional(value: Any, convert) -> Any:
    return None if value is None else convert(value)


# —————————————————————— WHAT IS READ ——————————————————————


@dataclass(frozen=True)
class Money:
    amount: Decimal
    currency: str

    @classmethod
    def from_json(cls, message: dict[str, Any]) -> Self:
        return cls(Decimal(str(message["amount"])), message["currency"])

    def to_json(self) -> dict[str, Any]:
        return {"amount": _number(self.amount), "currency": self.currency}


@dataclass(frozen=True)
class Segment:
    """One flight, as Google shows it. Its times are the clocks of its own airports, without offset:
    Google gives none, and the Api places them in time with its airport catalog."""

    designator: str
    operating_carrier: str
    codeshares: tuple[str, ...]
    origin: str
    destination: str
    departure_local: datetime
    arrival_local: datetime
    cabin: str
    aircraft: str | None = None
    pitch: str | None = None
    co2_grams: int | None = None
    announced_duration: timedelta | None = None
    operated_by: str | None = None
    """The operating carrier's NAME, when Google says another carrier flies it ("Level"): it gives
    no code for it. None: the carrier selling the flight flies it."""

    @classmethod
    def from_json(cls, message: dict[str, Any]) -> Self:
        return cls(
            message["designator"], message["operatingCarrier"], tuple(message["codeshares"]),
            message["from"], message["to"],
            parse_local(message["departureLocal"]), parse_local(message["arrivalLocal"]),
            message["cabin"], message["aircraft"], message["pitch"], message["co2Grams"],
            _optional(message["announcedDuration"], parse_duration), message["operatedBy"])

    def to_json(self) -> dict[str, Any]:
        return {
            "designator": self.designator,
            "operatingCarrier": self.operating_carrier,
            "codeshares": list(self.codeshares),
            "from": self.origin,
            "to": self.destination,
            "departureLocal": format_local(self.departure_local),
            "arrivalLocal": format_local(self.arrival_local),
            "cabin": self.cabin,
            "aircraft": self.aircraft,
            "pitch": self.pitch,
            "co2Grams": self.co2_grams,
            "announcedDuration": _optional(self.announced_duration, format_duration),
            "operatedBy": self.operated_by,
        }


@dataclass(frozen=True)
class Journey:
    segments: tuple[Segment, ...]

    @classmethod
    def from_json(cls, message: dict[str, Any]) -> Self:
        return cls(tuple(Segment.from_json(segment) for segment in message["segments"]))

    def to_json(self) -> dict[str, Any]:
        return {"segments": [segment.to_json() for segment in self.segments]}


def _journeys(message: dict[str, Any]) -> tuple[Journey, ...]:
    return tuple(Journey.from_json(journey) for journey in message["journeys"])


@dataclass(frozen=True)
class Sighting:
    """A price Google displays on a results page: no seller, no booking link."""

    journeys: tuple[Journey, ...]
    price: Money
    self_transfer: bool = False
    """Google put the trip together from several tickets ("Self transfer"). The worker says it;
    what to do with it is the Api's business."""

    @classmethod
    def from_json(cls, message: dict[str, Any]) -> Self:
        return cls(_journeys(message), Money.from_json(message["price"]), message["selfTransfer"])

    def to_json(self) -> dict[str, Any]:
        return {
            "journeys": [journey.to_json() for journey in self.journeys],
            "price": self.price.to_json(),
            "selfTransfer": self.self_transfer,
        }


@dataclass(frozen=True)
class Ticket:
    """A price read on a booking panel: one seller, verified, with the link to book it."""

    journeys: tuple[Journey, ...]
    price: Money
    seller: str
    seller_kind: str
    checked_bag_included: bool
    observed_at: datetime
    booking_link: str | None = None

    @classmethod
    def from_json(cls, message: dict[str, Any]) -> Self:
        return cls(
            _journeys(message), Money.from_json(message["price"]), message["seller"], message["sellerKind"],
            message["checkedBagIncluded"], parse_instant(message["observedAt"]), message["bookingLink"])

    def to_json(self) -> dict[str, Any]:
        return {
            "journeys": [journey.to_json() for journey in self.journeys],
            "price": self.price.to_json(),
            "seller": self.seller,
            "sellerKind": self.seller_kind,
            "checkedBagIncluded": self.checked_bag_included,
            "observedAt": self.observed_at.isoformat(),
            "bookingLink": self.booking_link,
        }


# —————————————————————— WHAT THE API ASKS ——————————————————————


@dataclass(frozen=True)
class PriceQuery:
    """One search to run on Google Flights."""

    origin: str
    destination: str
    trip_type: str
    departure_from: date
    departure_to: date
    return_from: date | None
    return_to: date | None
    baggage: str
    depart_after: time | None = None
    arrive_before: time | None = None
    return_depart_after: time | None = None
    return_arrive_before: time | None = None

    @classmethod
    def from_json(cls, message: dict[str, Any]) -> Self:
        return cls(
            message["from"], message["to"], message["tripType"],
            date.fromisoformat(message["departureFrom"]), date.fromisoformat(message["departureTo"]),
            _optional(message["returnFrom"], date.fromisoformat), _optional(message["returnTo"], date.fromisoformat),
            message["baggage"],
            _optional(message["departAfter"], time.fromisoformat), _optional(message["arriveBefore"], time.fromisoformat),
            _optional(message["returnDepartAfter"], time.fromisoformat),
            _optional(message["returnArriveBefore"], time.fromisoformat))

    def to_json(self) -> dict[str, Any]:
        return {
            "from": self.origin,
            "to": self.destination,
            "tripType": self.trip_type,
            "departureFrom": self.departure_from.isoformat(),
            "departureTo": self.departure_to.isoformat(),
            "returnFrom": _optional(self.return_from, date.isoformat),
            "returnTo": _optional(self.return_to, date.isoformat),
            "baggage": self.baggage,
            "departAfter": _optional(self.depart_after, time.isoformat),
            "arriveBefore": _optional(self.arrive_before, time.isoformat),
            "returnDepartAfter": _optional(self.return_depart_after, time.isoformat),
            "returnArriveBefore": _optional(self.return_arrive_before, time.isoformat),
        }


@dataclass(frozen=True)
class ClaimedJob:
    """A job to do: the query of a results page, or the sighting whose panel to read. The lease
    names this claim and no other; every answer about the job brings it back."""

    job_id: UUID
    lease_id: UUID
    kind: JobKind
    currency: str
    query: PriceQuery | None
    sighting: Sighting | None

    @classmethod
    def from_json(cls, message: dict[str, Any]) -> Self:
        _checked(message)
        return cls(
            UUID(message["jobId"]), UUID(message["leaseId"]), JobKind(message["kind"]), message["currency"],
            _optional(message["query"], PriceQuery.from_json), _optional(message["sighting"], Sighting.from_json))

    def to_json(self) -> dict[str, Any]:
        return {
            "contract": CONTRACT,
            "jobId": str(self.job_id),
            "leaseId": str(self.lease_id),
            "kind": self.kind.value,
            "currency": self.currency,
            "query": _optional(self.query, PriceQuery.to_json),
            "sighting": _optional(self.sighting, Sighting.to_json),
        }


# —————————————————————— WHAT THE WORKER SAYS ——————————————————————


@dataclass(frozen=True)
class Progress:
    """Still on it: renews the lease."""

    lease_id: UUID
    loads_done: int
    average_load_seconds: float

    @classmethod
    def from_json(cls, message: dict[str, Any]) -> Self:
        _checked(message)
        return cls(UUID(message["leaseId"]), message["loadsDone"], float(message["averageLoadSeconds"]))

    def to_json(self) -> dict[str, Any]:
        return {
            "contract": CONTRACT,
            "leaseId": str(self.lease_id),
            "loadsDone": self.loads_done,
            "averageLoadSeconds": self.average_load_seconds,
        }


@dataclass(frozen=True)
class Result:
    """What the worker made of a job: read (a list, maybe empty), could not measure (a reason),
    or degraded. Built only in a form the Api accepts: a missing list must never read as "no flight"."""

    lease_id: UUID
    status: ResultStatus
    reason: str | None = None
    sightings: tuple[Sighting, ...] | None = None
    tickets: tuple[Ticket, ...] | None = None

    def __post_init__(self) -> None:
        lists = (self.sightings is not None) + (self.tickets is not None)
        if self.status is ResultStatus.DONE and lists != 1:
            raise ValueError("a done result carries its sightings or its tickets, one list, maybe empty")
        if self.status is not ResultStatus.DONE and lists != 0:
            raise ValueError(f"a {self.status.value.lower()} result measured nothing: it carries no list")
        if self.status is ResultStatus.FAILED and not (self.reason or "").strip():
            raise ValueError("a failed result says why the job could not be measured")

    @classmethod
    def page_read(cls, lease_id: UUID, sightings) -> Self:
        return cls(lease_id, ResultStatus.DONE, sightings=tuple(sightings))

    @classmethod
    def panel_read(cls, lease_id: UUID, tickets) -> Self:
        return cls(lease_id, ResultStatus.DONE, tickets=tuple(tickets))

    @classmethod
    def failed(cls, lease_id: UUID, reason: str) -> Self:
        return cls(lease_id, ResultStatus.FAILED, reason=reason)

    @classmethod
    def degraded(cls, lease_id: UUID, reason: str | None = None) -> Self:
        return cls(lease_id, ResultStatus.DEGRADED, reason=reason)

    @classmethod
    def from_json(cls, message: dict[str, Any]) -> Self:
        _checked(message)
        sightings, tickets = message["sightings"], message["tickets"]
        return cls(
            UUID(message["leaseId"]), ResultStatus(message["status"]), message["reason"],
            None if sightings is None else tuple(Sighting.from_json(s) for s in sightings),
            None if tickets is None else tuple(Ticket.from_json(t) for t in tickets))

    def to_json(self) -> dict[str, Any]:
        return {
            "contract": CONTRACT,
            "leaseId": str(self.lease_id),
            "status": self.status.value,
            "reason": self.reason,
            "sightings": None if self.sightings is None else [s.to_json() for s in self.sightings],
            "tickets": None if self.tickets is None else [t.to_json() for t in self.tickets],
        }


@dataclass(frozen=True)
class SessionReport:
    """The state of the Google session: while it is expired, the Api hands out nothing."""

    state: SessionState

    @classmethod
    def from_json(cls, message: dict[str, Any]) -> Self:
        _checked(message)
        return cls(SessionState(message["state"]))

    def to_json(self) -> dict[str, Any]:
        return {"contract": CONTRACT, "state": self.state.value}
