"""`python -m scraper` refuses to start without what it needs, before any browser is launched."""

import asyncio
import contextlib
import logging

import pytest

from scraper import __main__ as entry
from scraper.google.browser import HEADED_ENV, PROFILE_ENV


@pytest.fixture
def configured(monkeypatch, tmp_path):
    monkeypatch.setenv("INTERLINEA_API_URL", "https://api.test")
    monkeypatch.setenv("INTERLINEA_WORKER_TOKEN", "worker-token")
    monkeypatch.setenv(PROFILE_ENV, str(tmp_path))
    monkeypatch.setattr(entry, "open_browser", lambda: pytest.fail("no browser may be launched"))


@pytest.mark.parametrize("missing", ["INTERLINEA_API_URL", "INTERLINEA_WORKER_TOKEN"])
def test_without_the_api_or_its_token_the_worker_stops_and_says_which(configured, monkeypatch, caplog, missing):
    monkeypatch.delenv(missing)

    with caplog.at_level(logging.ERROR, logger="scraper"):
        assert entry.run() == 1
    assert f"{missing} is not set" in caplog.text


def test_without_a_profile_the_worker_stops_and_says_so(configured, monkeypatch, caplog):
    monkeypatch.delenv(PROFILE_ENV)

    with caplog.at_level(logging.ERROR, logger="scraper"):
        assert entry.run() == 1
    assert PROFILE_ENV in caplog.text


def test_a_window_asked_with_a_wrong_value_stops_the_worker_before_any_browser(configured, monkeypatch, caplog):
    monkeypatch.setenv(HEADED_ENV, "yes")

    with caplog.at_level(logging.ERROR, logger="scraper"):
        assert entry.run() == 1
    assert HEADED_ENV in caplog.text


def test_a_window_asked_opens_the_browser_with_it_and_says_so(configured, monkeypatch, caplog):
    opened = []

    @contextlib.asynccontextmanager
    async def browser(**options):
        opened.append(options)
        raise asyncio.CancelledError  # stops the worker as SIGTERM does, before any page
        yield

    monkeypatch.setattr(entry, "open_browser", browser)
    monkeypatch.setenv(HEADED_ENV, "1")

    with caplog.at_level(logging.WARNING, logger="scraper"):
        assert entry.run() == 0
    assert opened == [{"headed": True}]
    assert "browser window shown" in caplog.text
