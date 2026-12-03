"""The browser on the Google profile, without launching Chromium: Playwright is played by fakes."""

import logging
import os
import stat

import pytest

from scraper.google import browser
from scraper.google.browser import (
    CONSENT_COOKIES,
    HEADED_ENV,
    PROFILE_ENV,
    BrowserNotConfigured,
    ProfileBusy,
    ProfileUnusable,
    browser_headed,
    open_browser,
    profile_lock,
    profile_path,
    prune_caches,
    remove_stale_locks,
)

SESSION = ("Local State", "Default/Cookies", "Default/Login Data", "Default/Preferences", "Default/Local Storage/leveldb")
"""What carries the Google session in a Chromium profile: never pruned."""


@pytest.fixture
def profile(tmp_path, monkeypatch):
    """A Chromium profile as the volume holds it: session files, and caches a day of use leaves."""
    directory = tmp_path / "profile"
    for name in SESSION:
        (directory / name).parent.mkdir(parents=True, exist_ok=True)
        (directory / name).write_text("session")
    for name in ("Default/Cache", "Default/Code Cache", "GPUPersistentCache"):
        (directory / name).mkdir(parents=True)
        (directory / name / "entry").write_text("cache")
    monkeypatch.setenv(PROFILE_ENV, str(directory))
    return directory


def tree(directory) -> list[str]:
    """Every file of the profile, relative to it: what pruning left."""
    return sorted(str(path.relative_to(directory)) for path in directory.rglob("*") if path.is_file())


# —————————————————————— WHICH PROFILE ——————————————————————


def test_without_the_variable_the_profile_is_refused_and_named(monkeypatch):
    monkeypatch.delenv(PROFILE_ENV, raising=False)

    with pytest.raises(ProfileUnusable, match=PROFILE_ENV):
        profile_path()


def test_a_profile_that_is_not_a_directory_is_refused(tmp_path, monkeypatch):
    (tmp_path / "file").write_text("")
    monkeypatch.setenv(PROFILE_ENV, str(tmp_path / "file"))

    with pytest.raises(ProfileUnusable, match="not a directory"):
        profile_path()


def test_the_profile_path_is_absolute_and_resolved(profile, tmp_path, monkeypatch):
    # One notion of the profile: a link and its target must not make two lock files.
    (tmp_path / "link").symlink_to(profile)
    monkeypatch.chdir(tmp_path)
    monkeypatch.setenv(PROFILE_ENV, "link/")

    assert profile_path() == str(profile)


# —————————————————————— THE LOCK ——————————————————————


async def test_a_second_holder_of_the_profile_is_refused(profile):
    async with profile_lock(str(profile)):
        with pytest.raises(ProfileBusy):
            async with profile_lock(str(profile)):
                pass


async def test_the_lock_is_released_on_exit(profile):
    async with profile_lock(str(profile)):
        pass

    async with profile_lock(str(profile)):
        pass


async def test_the_lock_is_released_when_the_body_raises(profile):
    with pytest.raises(RuntimeError):
        async with profile_lock(str(profile)):
            raise RuntimeError("body")

    async with profile_lock(str(profile)):
        pass


async def test_the_lock_file_is_beside_the_profile_not_inside(profile):
    async with profile_lock(str(profile)):
        assert (profile.parent / "profile.lock").exists()
        assert not (profile / "profile.lock").exists()


async def test_a_trailing_slash_locks_the_same_file(profile):
    async with profile_lock(str(profile) + "/"):
        with pytest.raises(ProfileBusy):
            async with profile_lock(str(profile)):
                pass


async def test_the_lock_file_is_private(profile):
    async with profile_lock(str(profile)):
        mode = stat.S_IMODE(os.stat(profile.parent / "profile.lock").st_mode)

    assert mode == 0o600


# —————————————————————— CHROMIUM'S OWN LOCKS ——————————————————————


def test_the_locks_a_dead_chromium_left_are_removed(profile):
    # A pod restarted after a crash: SingletonLock would stop every launch on "profile in use".
    # Chromium leaves them as dangling links, named after the host that held the profile.
    (profile / "SingletonLock").symlink_to("worker-7f9c-4242")
    (profile / "SingletonCookie").symlink_to("6716358391234567")
    (profile / "SingletonSocket").symlink_to("/tmp/.org.chromium.Chromium.x/SingletonSocket")

    remove_stale_locks(str(profile))

    assert not any(os.path.lexists(profile / name) for name in ("SingletonLock", "SingletonCookie", "SingletonSocket"))
    assert tree(profile) == sorted([*SESSION, "Default/Cache/entry", "Default/Code Cache/entry", "GPUPersistentCache/entry"])


# —————————————————————— PRUNING ——————————————————————


def test_pruning_removes_the_caches_and_keeps_the_session(profile):
    removed = prune_caches(str(profile))

    assert removed == 3
    assert tree(profile) == sorted(SESSION)


def test_pruning_reaches_the_caches_inside_the_default_profile(profile):
    # Chromium keeps most of its caches in Default/, one level down.
    for name in ("Default/GPUCache", "Default/DawnWebGPUCache", "Default/DawnGraphiteCache", "GraphiteDawnCache",
                 "component_crx_cache"):
        (profile / name).mkdir(parents=True)
        (profile / name / "entry").write_text("cache")

    removed = prune_caches(str(profile))

    assert removed == 8
    assert tree(profile) == sorted(SESSION)


def test_pruning_unlinks_a_linked_cache_without_following_it(profile, tmp_path):
    elsewhere = tmp_path / "elsewhere"
    elsewhere.mkdir()
    (elsewhere / "keep").write_text("not ours")
    (profile / "GraphiteDawnCache").symlink_to(elsewhere)

    prune_caches(str(profile))

    assert not os.path.lexists(profile / "GraphiteDawnCache")
    assert (elsewhere / "keep").exists()


def test_pruning_a_profile_without_caches_removes_nothing(tmp_path):
    (tmp_path / "Local State").write_text("session")

    assert prune_caches(str(tmp_path)) == 0


# —————————————————————— THE BROWSER ——————————————————————


class FakeContext:
    def __init__(self, events: list[str]):
        self.events = events
        self.cookies: list[dict] = []

    async def add_cookies(self, cookies):
        self.cookies.extend(cookies)
        self.events.append("cookies")

    async def close(self):
        self.events.append("close")


class FakePlaywright:
    """Playwright as `async with async_playwright() as p` hands it: only Chromium is used."""

    def __init__(self, events: list[str]):
        self.events = events
        self.launched: list[tuple[str, dict]] = []
        self.context = FakeContext(events)
        self.chromium = self

    async def launch_persistent_context(self, directory, **options):
        self.launched.append((directory, options))
        self.events.append("launch")
        return self.context

    async def __aenter__(self):
        return self

    async def __aexit__(self, *_):
        return False


@pytest.fixture
def fake_playwright(monkeypatch):
    events: list[str] = []
    fake = FakePlaywright(events)
    monkeypatch.setattr(browser, "_playwright", lambda: fake)

    async def stealth(context):
        events.append("stealth")
        fake.stealthed = context

    monkeypatch.setattr(browser, "_apply_stealth", stealth)
    monkeypatch.setattr(browser, "prune_caches", lambda directory: events.append("prune") or 0)
    return fake


async def test_the_browser_opens_the_profile_itself_not_a_copy(profile, fake_playwright):
    # What Google rewrites while a page loads must stay on the volume.
    async with open_browser() as context:
        assert context is fake_playwright.context

    assert fake_playwright.launched[0][0] == str(profile)


async def test_the_browser_is_headless_in_english_on_paris_time(profile, fake_playwright):
    # en-US: the price readers only understand its thousands separator.
    async with open_browser():
        pass

    options = fake_playwright.launched[0][1]
    assert (options["headless"], options["locale"], options["timezone_id"]) == (True, "en-US", "Europe/Paris")


async def test_the_browser_shows_its_window_when_asked(profile, fake_playwright):
    async with open_browser(headed=True):
        pass

    assert fake_playwright.launched[0][1]["headless"] is False


@pytest.mark.parametrize(("value", "headed"), [(None, False), ("", False), ("0", False), ("1", True)])
def test_the_window_is_shown_only_when_the_variable_says_1(monkeypatch, value, headed):
    if value is None:
        monkeypatch.delenv(HEADED_ENV, raising=False)
    else:
        monkeypatch.setenv(HEADED_ENV, value)

    assert browser_headed() is headed


@pytest.mark.parametrize("value", ["true", "yes", "2", " 1"])
def test_any_other_value_is_refused_and_named(monkeypatch, value):
    # A typo must not look like a window that was asked for and silently not shown.
    monkeypatch.setenv(HEADED_ENV, value)

    with pytest.raises(BrowserNotConfigured, match=HEADED_ENV):
        browser_headed()


async def test_the_browser_is_the_full_chromium_not_the_headless_shell(profile, fake_playwright):
    # The binary the session was opened with by hand: the headless shell is another build.
    async with open_browser():
        pass

    assert fake_playwright.launched[0][1]["channel"] == "chromium"


async def test_stealth_is_applied_to_the_context(profile, fake_playwright):
    # Without it navigator.webdriver is true, and Google serves the carriers' prices only.
    async with open_browser():
        pass

    assert fake_playwright.stealthed is fake_playwright.context


async def test_the_consent_cookies_are_set_before_any_page(profile, fake_playwright):
    # Without them a Google page lands on consent.google.com and is never read.
    async with open_browser():
        fake_playwright.events.append("body")

    assert fake_playwright.context.cookies == list(CONSENT_COOKIES)
    assert fake_playwright.events.index("cookies") < fake_playwright.events.index("body")


async def test_the_browser_is_closed_then_the_caches_pruned_even_when_the_body_raises(profile, fake_playwright):
    with pytest.raises(RuntimeError):
        async with open_browser():
            raise RuntimeError("page did not load")

    assert fake_playwright.events[-2:] == ["close", "prune"]


async def test_the_stale_chromium_locks_are_removed_before_launching(profile, fake_playwright):
    (profile / "SingletonLock").symlink_to("worker-7f9c-4242")

    async with open_browser():
        left = (profile / "SingletonLock").is_symlink()

    assert not left


async def test_a_profile_held_by_another_process_is_not_launched(profile, fake_playwright):
    async with profile_lock(str(profile)):
        with pytest.raises(ProfileBusy):
            async with open_browser():
                pass

    assert fake_playwright.launched == []


async def test_a_pruning_failure_is_logged_and_lets_the_body_s_result_through(profile, fake_playwright, monkeypatch, caplog):
    def broken(directory):
        raise PermissionError("read-only volume")

    monkeypatch.setattr(browser, "prune_caches", broken)

    with caplog.at_level(logging.WARNING, logger="scraper.google.browser"):
        async with open_browser():
            verdict = "alive"

    assert verdict == "alive"
    assert "read-only volume" in caplog.text


async def test_the_real_stealth_is_applied_to_what_it_is_given(monkeypatch):
    # The indirection itself: the context is passed on, not a page, not the Stealth instance.
    applied = []

    class FakeStealth:
        async def apply_stealth_async(self, target):
            applied.append(target)

    monkeypatch.setattr("playwright_stealth.Stealth", FakeStealth)
    context = object()

    await browser._apply_stealth(context)

    assert applied == [context]
