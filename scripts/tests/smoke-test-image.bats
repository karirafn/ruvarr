#!/usr/bin/env bats

bats_require_minimum_version 1.5.0

setup() {
  script="$BATS_TEST_DIRNAME/../smoke-test-image.sh"
  stub_dir="$BATS_TEST_TMPDIR/bin"
  mkdir -p "$stub_dir"
  export DOCKER_LOG="$BATS_TEST_TMPDIR/docker.log"
  : > "$DOCKER_LOG"
  export SMOKE_TIMEOUT_SECONDS=3

  # Stands in for docker. HEALTH_OK=yes makes `curl` succeed, STOPPED=yes reports the container as
  # not running and FFMPEG_OK=no makes `ffmpeg` fail. Every call is logged.
  cat > "$stub_dir/docker" <<'STUB'
#!/usr/bin/env bash
echo "$*" >> "$DOCKER_LOG"
case "$1" in
  run) echo "container-1" ;;
  inspect) [[ "${STOPPED:-no}" == "yes" ]] && echo false || echo true ;;
  exec)
    case "$3" in
      curl) [[ "${HEALTH_OK:-yes}" == "yes" ]] ;;
      /usr/bin/ffmpeg) [[ "${FFMPEG_OK:-yes}" == "yes" ]] ;;
    esac ;;
  logs) echo "app log line" ;;
  rm) ;;
esac
STUB
  chmod +x "$stub_dir/docker"
  PATH="$stub_dir:$PATH"
}

removed() {
  grep -qxF "rm --force container-1" "$DOCKER_LOG"
}

@test "succeeds when /health answers and ffmpeg runs" {
  run --separate-stderr "$script" image:tag

  [ "$status" -eq 0 ]
  grep -qxF "exec container-1 /usr/bin/ffmpeg -version" "$DOCKER_LOG"
}

@test "removes the container on success" {
  run --separate-stderr "$script" image:tag

  removed
}

@test "starts the container detached, offline, as 99:100 with tmpfs data and no published port" {
  run --separate-stderr "$script" image:tag

  run grep '^run ' "$DOCKER_LOG"
  [ "$output" = "run --detach --network none --user 99:100 --tmpfs /app/data:mode=1777 --tmpfs /data/torrents:mode=1777 --env Ruvarr__DownloadsRoot=/data/torrents image:tag" ]
}

@test "fails with the logs when the container stops before it is healthy" {
  export STOPPED=yes HEALTH_OK=no

  run --separate-stderr "$script" image:tag

  [ "$status" -ne 0 ]
  [[ "$stderr" == *"app log line"* ]]
  ! grep -q '^exec ' "$DOCKER_LOG"
}

@test "removes the container after it stopped" {
  export STOPPED=yes

  run --separate-stderr "$script" image:tag

  removed
}

@test "fails with the logs when /health does not succeed within the limit" {
  export HEALTH_OK=no SMOKE_TIMEOUT_SECONDS=1

  run --separate-stderr "$script" image:tag

  [ "$status" -ne 0 ]
  [[ "$stderr" == *"app log line"* ]]
  ! grep -q 'ffmpeg' "$DOCKER_LOG"
}

@test "removes the container when the time limit is reached" {
  export HEALTH_OK=no SMOKE_TIMEOUT_SECONDS=1

  run --separate-stderr "$script" image:tag

  removed
}

@test "fails with the logs when ffmpeg fails" {
  export FFMPEG_OK=no

  run --separate-stderr "$script" image:tag

  [ "$status" -ne 0 ]
  [[ "$stderr" == *"app log line"* ]]
}

@test "removes the container when ffmpeg fails" {
  export FFMPEG_OK=no

  run --separate-stderr "$script" image:tag

  removed
}

@test "fails with usage when the image is missing" {
  run --separate-stderr "$script"

  [ "$status" -eq 2 ]
  [[ "$stderr" == *"usage"* ]]
  [ ! -s "$DOCKER_LOG" ]
}
