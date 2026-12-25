#!/usr/bin/env bats

bats_require_minimum_version 1.5.0

setup() {
  script="$BATS_TEST_DIRNAME/../image-version.sh"
  image="ghcr.io/karirafn/ruvarr"
  stub_dir="$BATS_TEST_TMPDIR/bin"
  mkdir -p "$stub_dir"
  export TAKEN_TAGS_FILE="$BATS_TEST_TMPDIR/taken"
  export INSPECT_LOG="$BATS_TEST_TMPDIR/inspected"
  : > "$TAKEN_TAGS_FILE"
  : > "$INSPECT_LOG"

  # Stands in for `docker buildx imagetools inspect <ref>`. A tag listed in
  # TAKEN_TAGS_FILE exists; any other prints the "not found" error captured from
  # `docker buildx imagetools inspect ghcr.io/karirafn/ruvarr:1999.01.01` against ghcr.io.
  # INSPECT_ERROR, when set, is printed instead for every reference.
  cat > "$stub_dir/docker" <<'EOF'
#!/usr/bin/env bash
ref="${*: -1}"
echo "$ref" >> "$INSPECT_LOG"
if [[ -n "${INSPECT_ERROR:-}" ]]; then
  echo "$INSPECT_ERROR" >&2
  exit 1
fi
if grep -qxF "$ref" "$TAKEN_TAGS_FILE"; then
  echo "Name: $ref"
  exit 0
fi
echo "ERROR: $ref: not found" >&2
exit 1
EOF
  chmod +x "$stub_dir/docker"
  PATH="$stub_dir:$PATH"
}

take() {
  echo "$image:$1" >> "$TAKEN_TAGS_FILE"
}

@test "prints the date when no image has that tag" {
  run --separate-stderr "$script" "$image" 2026.12.24

  [ "$status" -eq 0 ]
  [ "$output" = "2026.12.24" ]
  [ "$(cat "$INSPECT_LOG")" = "$image:2026.12.24" ]
}

@test "prints the date with .2 when the date is taken" {
  take 2026.12.27

  run --separate-stderr "$script" "$image" 2026.12.27

  [ "$status" -eq 0 ]
  [ "$output" = "2026.12.27.2" ]
}

@test "prints the date with .3 when the date and .2 are taken" {
  take 2026.12.27
  take 2026.12.27.2

  run --separate-stderr "$script" "$image" 2026.12.27

  [ "$status" -eq 0 ]
  [ "$output" = "2026.12.27.3" ]
}

@test "keeps the leading zeros of the date" {
  take 2026.01.05

  run --separate-stderr "$script" "$image" 2026.01.05

  [ "$status" -eq 0 ]
  [ "$output" = "2026.01.05.2" ]
}

@test "fails without printing a version when inspect fails for another reason" {
  export INSPECT_ERROR="ERROR: failed to authorize: failed to fetch anonymous token: unexpected status: 401 Unauthorized"

  run --separate-stderr "$script" "$image" 2026.12.24

  [ "$status" -ne 0 ]
  [ -z "$output" ]
  [[ "$stderr" == *"401 Unauthorized"* ]]
}

@test "fails without printing a version when a later candidate fails for another reason" {
  take 2026.12.24
  cat > "$stub_dir/docker" <<'EOF'
#!/usr/bin/env bash
ref="${*: -1}"
if grep -qxF "$ref" "$TAKEN_TAGS_FILE"; then exit 0; fi
echo "ERROR: $ref: unexpected status: 500 Internal Server Error" >&2
exit 1
EOF

  run --separate-stderr "$script" "$image" 2026.12.24

  [ "$status" -ne 0 ]
  [ -z "$output" ]
}

@test "fails with usage when the date is missing" {
  run --separate-stderr "$script" "$image"

  [ "$status" -ne 0 ]
  [ -z "$output" ]
  [[ "$stderr" == *"usage"* ]]
}
