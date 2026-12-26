---
reaches: external-contract
---

# 0020. A finished file does not depend on MP4 edit lists

## Context

Cutting the start of an H.264 file without re-encoding is only possible at a keyframe. An MP4 edit list can hide the frames between the keyframe and the cut, so the result plays exactly. Library tools that convert MP4 to MKV after import drop the edit list, because MKV has none: the hidden seconds come back and the subtitles shift.

## Decision

Ruvarr hands over files whose streams all start at zero and contain only what should be seen. A start cut re-encodes the video from the cut to the next keyframe and copies the rest. Sound and subtitles are cut separately with an output-side seek. A file that can't be joined this way is left untrimmed. Copying from the previous keyframe was rejected because it leaves up to several seconds of the previous program; re-encoding the whole file was rejected for its time and quality cost.
