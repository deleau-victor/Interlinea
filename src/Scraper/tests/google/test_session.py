"""Is the Google session alive? Judged without a browser: a fake page says where it landed."""

import json
import logging
from datetime import UTC, datetime, timedelta

import pytest
from playwright.async_api import TimeoutError as PlaywrightTimeout

from scraper.api.contract import SessionState
from scraper.google.session import (
    SessionCheckFailed,
    StealthMissing,
    check_and_record,
    check_session,
    judge,
)

NOW = datetime(2026, 12, 2, 9, 0, tzinfo=UTC)


# —————————————————————— THE VERDICT ——————————————————————


def test_staying_on_myaccount_is_alive():
    assert judge("https://myaccount.google.com/?pli=1", webdriver=False) is SessionState.ALIVE


def test_a_redirect_to_the_sign_in_page_is_expired():
    url = "https://accounts.google.com/v3/signin/identifier?continue=https://myaccount.google.com/"

    assert judge(url, webdriver=False) is SessionState.EXPIRED


@pytest.mark.parametrize("url", [
    "https://consent.google.com/ml?continue=https://myaccount.google.com/",
    "https://www.google.com/sorry/index?continue=https://myaccount.google.com/",
    "https://myaccount.google.com.evil.test/",
    "http://myaccount.google.com/",
])
def test_anywhere_but_myaccount_is_not_alive(url):
    # Concluding "alive" on an unexpected page would make the check as silent as the risk it watches.
    assert judge(url, webdriver=False) is SessionState.EXPIRED


def test_a_browser_seen_as_automated_is_a_configuration_error_not_an_expired_session():
    # A new profile would not change it: reporting "expired" would pause every search for nothing.
    with pytest.raises(StealthMissing):
        judge("https://myaccount.google.com/", webdriver=True)


# —————————————————————— THE VISIT ——————————————————————


class FakePage:
    def __init__(self, lands_on: str, webdriver: bool = False, fails: Exception | None = None):
        self.url = "about:blank"
        self.lands_on, self.webdriver, self.fails = lands_on, webdriver, fails
        self.visited: list[str] = []
        self.closed = False

    async def goto(self, url, **_):
        self.visited.append(url)
        if self.fails:
            raise self.fails
        self.url = self.lands_on

    async def wait_for_timeout(self, _):
        pass

    async def evaluate(self, script):
        assert "webdriver" in script
        return self.webdriver

    async def close(self):
        self.closed = True


class FakeContext:
    def __init__(self, page: FakePage):
        self.page = page

    async def new_page(self):
        return self.page


async def test_the_visit_loads_myaccount_and_judges_where_it_landed():
    page = FakePage(lands_on="https://myaccount.google.com/")

    state = await check_session(FakeContext(page))

    assert (state, page.visited) == (SessionState.ALIVE, ["https://myaccount.google.com/"])
    assert page.closed


async def test_a_redirected_visit_is_expired():
    page = FakePage(lands_on="https://accounts.google.com/signin")

    assert await check_session(FakeContext(page)) is SessionState.EXPIRED


async def test_a_navigation_that_fails_is_not_an_expired_session():
    # A timeout says nothing about the session: it must not pause the searches.
    page = FakePage(lands_on="", fails=PlaywrightTimeout("Timeout 30000ms exceeded"))

    with pytest.raises(SessionCheckFailed):
        await check_session(FakeContext(page))
    assert page.closed


async def test_the_visit_reads_the_automation_flag_of_the_page():
    page = FakePage(lands_on="https://myaccount.google.com/", webdriver=True)

    with pytest.raises(StealthMissing):
        await check_session(FakeContext(page))


# —————————————————————— THE RECORD ——————————————————————


def record_of(profile) -> dict:
    return json.loads((profile.parent / f"{profile.name}.interlinea.json").read_text())


@pytest.fixture
def profile(tmp_path):
    directory = tmp_path / "profile"
    directory.mkdir()
    return directory


async def test_the_first_check_dates_the_profile_s_installation(profile):
    await check_and_record(FakeContext(FakePage("https://myaccount.google.com/")), str(profile), now=lambda: NOW)

    assert record_of(profile) == {"installedAt": NOW.isoformat(), "lastAliveAt": NOW.isoformat()}


async def test_an_alive_check_moves_the_last_alive_visit_and_keeps_the_installation(profile):
    page = FakePage("https://myaccount.google.com/")
    await check_and_record(FakeContext(page), str(profile), now=lambda: NOW)

    await check_and_record(FakeContext(FakePage("https://myaccount.google.com/")), str(profile), now=lambda: NOW + timedelta(hours=6))

    assert record_of(profile) == {"installedAt": NOW.isoformat(), "lastAliveAt": (NOW + timedelta(hours=6)).isoformat()}


async def test_an_expired_check_keeps_the_last_alive_visit(profile):
    # The day a session dies, the record says when it was last seen alive.
    await check_and_record(FakeContext(FakePage("https://myaccount.google.com/")), str(profile), now=lambda: NOW)

    state = await check_and_record(
        FakeContext(FakePage("https://accounts.google.com/signin")), str(profile), now=lambda: NOW + timedelta(hours=30))

    assert state is SessionState.EXPIRED
    assert record_of(profile)["lastAliveAt"] == NOW.isoformat()


async def test_every_check_is_logged_with_the_profile_s_age_and_its_last_alive_visit(profile, caplog):
    await check_and_record(FakeContext(FakePage("https://myaccount.google.com/")), str(profile), now=lambda: NOW)

    with caplog.at_level(logging.INFO, logger="scraper.google.session"):
        await check_and_record(
            FakeContext(FakePage("https://accounts.google.com/signin")), str(profile), now=lambda: NOW + timedelta(hours=30))

    assert "Expired" in caplog.text
    assert "profile age 30.0 h" in caplog.text
    assert f"last alive {NOW.isoformat()}" in caplog.text


async def test_a_failed_check_writes_nothing(profile):
    with pytest.raises(SessionCheckFailed):
        await check_and_record(
            FakeContext(FakePage("", fails=PlaywrightTimeout("Timeout"))), str(profile), now=lambda: NOW)

    assert not (profile.parent / "profile.interlinea.json").exists()
