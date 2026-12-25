#!/usr/bin/env bash
# Prints the first image version for the given UTC date ($2, YYYY.MM.DD) that has no tag on the image ($1):
# the date itself, then <date>.2, <date>.3 and so on, so that a version tag names exactly one image.
set -euo pipefail

if [[ $# -ne 2 ]]; then
  echo "usage: $0 <image> <YYYY.MM.DD>" >&2
  exit 2
fi

readonly image="$1" date="$2"

candidate="$date"
counter=1
while true; do
  if error=$(docker buildx imagetools inspect "$image:$candidate" 2>&1 >/dev/null); then
    counter=$((counter + 1))
    candidate="$date.$counter"
    continue
  fi

  if [[ "$error" == *": not found" ]]; then
    echo "$candidate"
    exit 0
  fi

  # Only "not found" proves the tag is free. Reading any other error (auth, rate limit, network) as free
  # would push over a published tag, so stop and let the run fail without publishing.
  echo "cannot tell whether $image:$candidate exists:" >&2
  echo "$error" >&2
  exit 1
done
