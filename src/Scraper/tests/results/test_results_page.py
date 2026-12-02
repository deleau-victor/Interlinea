"""Reading a results page's batches. The expected values were read on the page itself: the rows
it displayed (prices, "Self transfer" labels) and the expanded rows' times, on 2026-12-02."""

import copy
from datetime import datetime, timedelta
from decimal import Decimal
from pathlib import Path

import pytest

from scraper.results.page import (
    PageNotReadable,
    batch_in_document,
    batch_in_response,
    captcha_served,
    page_without_flights,
    read_batch,
)

FIXTURES = Path(__file__).parent / "fixtures"


def fixture(name: str) -> str:
    return (FIXTURES / name).read_text(encoding="utf-8")


def rich() -> list:
    return batch_in_document(fixture("results_document_rich.html"))


def prices(sightings) -> list[int]:
    return [int(sighting.price.amount) for sighting in sightings]


# —————————————————————— THE BATCHES OF ONE SEARCH ——————————————————————


def test_the_rich_document_gives_every_row_the_page_displayed_at_its_price():
    read = read_batch(rich(), "EUR")

    assert prices(read.sightings) == [803, 931, 1125, 1034, 1071, 1119, 1124, 1140, 1141, 1183, 1368, 1405, 1669, 1690, 7893]
    assert read.left_out == 0


def test_the_self_transfers_are_the_rows_labelled_so():
    read = read_batch(rich(), "EUR")

    assert [int(s.price.amount) for s in read.sightings if s.self_transfer] == [803, 1119, 1124, 1183, 1669]


def test_the_shopping_response_gives_the_rich_batch():
    read = read_batch(batch_in_response(fixture("results_shopping_response.txt")), "EUR")

    assert prices(read.sightings) == [803, 930, 1125, 1071, 1119, 1124, 1140, 1141, 1165, 1183, 1368, 1690]
    assert [int(s.price.amount) for s in read.sightings if s.self_transfer] == [803, 1119, 1124, 1183]


def test_the_first_batch_of_a_document_has_neither_the_agencies_nor_the_self_transfers():
    # The same search, the same load as the rows that then showed 803: this is why the document
    # alone is not enough.
    read = read_batch(batch_in_document(fixture("results_document_poor.html")), "EUR")

    assert prices(read.sightings) == [974, 1153, 1169, 1188, 1071, 1096, 1161, 1166, 1261, 1376, 1690]
    assert not any(s.self_transfer for s in read.sightings)


def test_the_price_is_in_the_currency_asked():
    read = read_batch(rich(), "PEN")

    assert read.sightings[0].price.currency == "PEN"
    assert read.sightings[0].price.amount == Decimal(803)


# —————————————————————— ONE ITINERARY ——————————————————————


def test_every_flight_of_a_self_transfer_has_the_times_the_expanded_row_shows():
    # Transavia to Madrid, Air Canada to Montreal, then to Lima: 07:40, 12:45, 16:45, landing at 00:15.
    outbound = read_batch(rich(), "EUR").sightings[0].journeys[0]

    assert [(s.designator, s.origin, s.destination, s.departure_local, s.arrival_local) for s in outbound.segments] == [
        ("TO4632", "ORY", "MAD", datetime(2027, 4, 29, 7, 40), datetime(2027, 4, 29, 9, 50)),
        ("AC835", "MAD", "YUL", datetime(2027, 4, 29, 12, 45), datetime(2027, 4, 29, 15, 5)),
        ("AC88", "YUL", "LIM", datetime(2027, 4, 29, 16, 45), datetime(2027, 4, 30, 0, 15)),
    ]


def test_a_flight_carries_its_aircraft_legroom_in_centimetres_co2_and_duration():
    # Air Europa: "Below average legroom (29 in)" then "Average legroom (31 in)", as displayed.
    outbound = read_batch(rich(), "EUR").sightings[1].journeys[0]

    assert [(s.designator, s.aircraft, s.pitch, s.announced_duration) for s in outbound.segments] == [
        ("UX1026", "Boeing 737MAX 8 Passenger", "74", timedelta(hours=2)),
        ("UX175", "Boeing 787", "79", timedelta(hours=11, minutes=40)),
    ]
    assert outbound.segments[0].co2_grams == 81071
    assert outbound.segments[1].arrival_local == datetime(2027, 4, 30, 4, 25)


def test_a_flight_carries_the_numbers_it_is_also_sold_under():
    # IB 125 is also LATAM's LA 5392; IB 570, before it, is sold under no other number.
    outbound = read_batch(rich(), "EUR").sightings[2].journeys[0]

    assert [(s.designator, s.codeshares) for s in outbound.segments] == [("IB570", ()), ("IB125", ("LA5392",))]


def test_a_flight_leaving_in_the_hour_after_midnight_keeps_its_time():
    # Google writes hour 0 as nothing: IB 121 leaves Madrid at 00:10.
    flights = [s for sighting in read_batch(rich(), "EUR").sightings for s in sighting.journeys[0].segments]

    assert {s.departure_local for s in flights if s.designator == "IB121"} == {datetime(2027, 4, 30, 0, 10)}


def test_the_carrier_sells_and_another_flies_it():
    read = read_batch(batch_in_document(fixture("poc_results_operated_by_level.html")), "EUR")
    flights = [s for sighting in read.sightings for s in sighting.journeys[0].segments]

    assert {(s.designator, s.operating_carrier, s.operated_by) for s in flights if s.operated_by} == {
        ("IB2611", "IB", "Level"), ("LA8067", "LA", "Latam Airlines Brasil"), ("LA8122", "LA", "Latam Airlines Brasil")}


def test_a_business_search_reads_business_cabins():
    read = read_batch(batch_in_document(fixture("poc_results_business.html")), "EUR")

    assert {s.cabin for sighting in read.sightings for s in sighting.journeys[0].segments} == {"Business"}


# —————————————————————— NEVER A PRICE ON A PARTIAL TRIP ——————————————————————


def _first_flight_of_the_cheapest(batch: list) -> list:
    return batch[2][0][0][0][2][0]


@pytest.mark.parametrize(("index", "value"), [(8, None), (10, None), (20, None), (21, [2027, 4]), (16, 2), (3, None)],
                         ids=["no departure time", "no arrival time", "no departure date", "broken arrival date",
                              "unknown cabin", "no origin"])
def test_an_itinerary_with_a_flight_not_read_whole_is_left_out_and_counted(index, value):
    batch = copy.deepcopy(rich())
    _first_flight_of_the_cheapest(batch)[index] = value

    read = read_batch(batch, "EUR")

    assert 803 not in prices(read.sightings)
    assert (len(read.sightings), read.left_out) == (14, 1)


def test_an_itinerary_without_a_price_is_left_out_and_counted():
    batch = copy.deepcopy(rich())
    batch[2][0][0][1][0][1] = None

    read = read_batch(batch, "EUR")

    assert 803 not in prices(read.sightings)
    assert read.left_out == 1


def test_a_batch_without_any_section_reads_nothing():
    batch = copy.deepcopy(rich())
    batch[2] = batch[3] = None

    assert (read_batch(batch, "EUR").sightings, read_batch(batch, "EUR").itineraries) == ([], 0)


# —————————————————————— WHERE THE BATCHES ARE ——————————————————————


def test_a_document_without_its_data_script_holds_no_batch():
    assert batch_in_document("<html><body><p>nothing</p></body></html>") is None


def test_a_broken_data_script_is_not_taken_for_no_batch():
    with pytest.raises(PageNotReadable, match="ds:1"):
        batch_in_document("<script>AF_initDataCallback({key: 'ds:1', hash: '9', data:[[1,2], [3</script>")


def test_the_last_batch_of_a_response_is_the_one_taken():
    body = ")]}'\n\n31\n[[\"wrb.fr\",null,\"[\\\"first\\\"]\"]]\n32\n[[\"wrb.fr\",null,\"[\\\"second\\\"]\"]]\n27\n[[\"e\",5,null,null,99]]\n"

    assert batch_in_response(body) == ["second"]


def test_a_response_without_a_batch_holds_none():
    assert batch_in_response(")]}'\n\n27\n[[\"e\",5,null,null,99]]\n") is None


def test_a_broken_response_is_not_taken_for_no_batch():
    with pytest.raises(PageNotReadable, match="shopping response"):
        batch_in_response(")]}'\n\n31\n[[\"wrb.fr\",null,\"[\\\"first\\\"\"]]\n")


# —————————————————————— WHAT ONLY THE DOM SAYS ——————————————————————


def test_the_captcha_is_recognised():
    assert captcha_served(fixture("poc_captcha.html"))
    assert not captcha_served(fixture("results_document_rich.html"))


def test_a_page_rendered_without_flight_says_no_flight():
    assert page_without_flights(fixture("poc_results_without_flights.html"))


@pytest.mark.parametrize("html", [
    "",
    "<html><body><div>loading</div></body></html>",
    '<div jsname="mG3Az"><ul><li class="pIav2d">CDG LIM 834</li></ul></div>',
], ids=["empty", "not rendered", "rows shown"])
def test_a_page_is_not_taken_for_no_flight_without_proof(html):
    assert not page_without_flights(html)
