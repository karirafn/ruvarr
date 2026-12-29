#!/usr/bin/env bash
# Starts the image ($1) the way the Unraid template does, without network access or settings, and exits 0
# only when /health answers with a success status in time and FFmpeg runs in the container.
# SMOKE_TIMEOUT_SECONDS (default 60) is the time limit for /health.
set -euo pipefail

if [[ $# -ne 1 ]]; then
  echo "usage: $0 <image>" >&2
  exit 2
fi

readonly image="$1"
readonly timeout_seconds="${SMOKE_TIMEOUT_SECONDS:-60}"

container=$(docker run --detach \
  --network none \
  --user 99:100 \
  --tmpfs /app/data:mode=1777 \
  --tmpfs /data/torrents:mode=1777 \
  --env Ruvarr__DownloadsRoot=/data/torrents \
  "$image")
# Removing on every exit means no failure path leaves a container behind.
trap 'docker rm --force "$container" >/dev/null 2>&1 || true' EXIT

fail() {
  echo "$1" >&2
  docker logs "$container" >&2 || true
  exit 1
}

healthy=false
for ((waited = 0; waited < timeout_seconds; waited++)); do
  if [[ "$(docker inspect --format '{{.State.Running}}' "$container")" != "true" ]]; then
    fail "container stopped before /health succeeded"
  fi
  if docker exec "$container" curl -fsS http://localhost:8080/health >/dev/null 2>&1; then
    healthy=true
    break
  fi
  sleep 1
done

if [[ "$healthy" != "true" ]]; then
  fail "/health did not succeed within $timeout_seconds seconds"
fi

docker exec "$container" /usr/bin/ffmpeg -version >/dev/null || fail "ffmpeg -version failed in the container"

echo "smoke test passed: $image"
