# The Django API. The dev compose uses the "dev" stage with the code mounted; the image that
# ships is the last stage: its entrypoint (docker/start.sh) migrates when MIGRATE_AT_START, then
# runs gunicorn (or the celery worker and beat, by the command of their services).
FROM python:3.14-slim-trixie AS base
COPY --from=ghcr.io/astral-sh/uv:0.13.9 /uv /uvx /bin/
ENV PYTHONDONTWRITEBYTECODE=1 PYTHONUNBUFFERED=1 UV_LINK_MODE=copy UV_COMPILE_BYTECODE=1 \
    UV_PROJECT_ENVIRONMENT=/opt/venv PATH=/opt/venv/bin:$PATH
WORKDIR /app

FROM base AS dev
COPY pyproject.toml uv.lock ./
RUN uv sync --frozen --no-install-project

FROM base AS build
COPY pyproject.toml uv.lock ./
RUN uv sync --frozen --no-install-project --no-dev
COPY . .
RUN DJANGO_COLLECTSTATIC=1 python manage.py collectstatic --noinput

FROM python:3.14-slim-trixie
ENV PYTHONDONTWRITEBYTECODE=1 PYTHONUNBUFFERED=1 PATH=/opt/venv/bin:$PATH
RUN useradd --system --uid 10001 app
WORKDIR /app
COPY --from=build /opt/venv /opt/venv
COPY --from=build /app /app
USER app
EXPOSE 8080
ENTRYPOINT ["sh", "/app/docker/start.sh"]
HEALTHCHECK --interval=10s --timeout=3s --start-period=30s CMD \
    python -c "import urllib.request; urllib.request.urlopen('http://localhost:8080/health/ready', timeout=2)"
CMD ["gunicorn", "config.wsgi", "--config", "config/gunicorn.py"]
