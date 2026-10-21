FROM python:3.12-slim

ENV PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1 \
    BUFFER_DIR=/var/lib/truck-sim/buffers \
    LOG_DIR=/var/lib/truck-sim/logs

WORKDIR /app
COPY pyproject.toml ./
COPY src/ src/
RUN pip install --no-cache-dir . \
 && useradd --system --create-home sim \
 && mkdir -p "$BUFFER_DIR" "$LOG_DIR" \
 && chown -R sim:sim /var/lib/truck-sim
COPY data/ data/
COPY scenarios/ scenarios/

USER sim
EXPOSE 8090
CMD ["truck-sim"]
