"""The chart and the worker agree on what the worker is given: a variable renamed on one side only
would start a worker without its profile, refusing to serve."""

from pathlib import Path

from scraper.google.browser import PROFILE_ENV

WORKER_TEMPLATE = Path(__file__).resolve().parents[3] / "deploy" / "helm" / "interlinea" / "templates" / "worker.yaml"


def test_the_chart_hands_the_worker_its_profile_under_the_name_it_reads():
    assert f"- name: {PROFILE_ENV}\n" in WORKER_TEMPLATE.read_text(encoding="utf-8")
