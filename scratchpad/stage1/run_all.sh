#!/bin/sh
# Stage 1: every harness under tools/, built fresh and run, one summary line each.
WT="/c/Users/irony/Downloads/Quill Gem - Fable/Quill/.claude/worktrees/screen-defects-26"
OUT="$WT/scratchpad/stage1/all"
mkdir -p "$OUT"
for T in LayerRoundTrip CloneRoundTrip ExportRotRoundTrip TextColourRoundTrip TextRotRoundTrip VeilRoundTrip HandleProof PanelProof PaperProof SeatProof TrimEngineProof PlacementProof; do
  sh "$WT/scratchpad/stage1/run_harness.sh" "$T" > "$OUT/$T.txt" 2>&1
  R=$?
  echo "$T exit $R :: $(grep -E 'HARNESS EXIT|BUILD FAILED' "$OUT/$T.txt" | tail -1)"
done
