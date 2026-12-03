# The worker. Built from its own folder:
#   podman build -t interlinea-worker src/Scraper
#
# Playwright's image carries the browsers of Playwright 1.59.0, the version uv.lock pins: a mismatch
# would launch no Chromium at all.
FROM mcr.microsoft.com/playwright/python:v1.59.0-noble

RUN apt-get update \
    && apt-get install -y --no-install-recommends ffmpeg \
    && rm -rf /var/lib/apt/lists/*

COPY --from=ghcr.io/astral-sh/uv:0.13.9 /uv /usr/local/bin/uv

# The Python the tests run on (.python-version, 3.14), installed where the unprivileged user can run it.
ENV UV_PYTHON_INSTALL_DIR=/opt/uv-python \
    UV_PROJECT_ENVIRONMENT=/app/.venv \
    UV_COMPILE_BYTECODE=1 \
    UV_LINK_MODE=copy \
    PYTHONUNBUFFERED=1

WORKDIR /app
COPY pyproject.toml uv.lock .python-version ./
RUN uv sync --locked --no-dev

COPY scraper/ scraper/

# The profile lives on a volume mounted at INTERLINEA_BROWSER_PROFILE, writable by this user.
USER pwuser
CMD ["/app/.venv/bin/python", "-m", "scraper"]
