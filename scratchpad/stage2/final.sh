#!/bin/sh
# Stage 2 final pass: the app built from a deleted bin\x64 with --no-incremental,
# every harness under tools/ built fresh and run, then every negative control fresh.
WT="/c/Users/irony/Downloads/Quill Gem - Fable/Quill/.claude/worktrees/screen-defects-26"
S="$WT/scratchpad/stage2"
mkdir -p "$S/all"
rm -rf "$WT/src/Quill/bin/x64"
dotnet build "$WT/src/Quill/Quill.csproj" -c Debug -p:Platform=x64 --no-incremental -nologo > "$S/build-final.log" 2>&1
echo "APP BUILD exit $? :: $(grep -E 'Warning\(s\)|Error\(s\)' "$S/build-final.log" | tr '\n' ' ')"
for T in LayerRoundTrip CloneRoundTrip ExportRotRoundTrip TextColourRoundTrip TextRotRoundTrip VeilRoundTrip HandleProof PanelProof PaperProof SeatProof TrimEngineProof PlacementProof PasteProof BitmapGateProof; do
  sh "$S/run_harness.sh" "$T" > "$S/all/$T.txt" 2>&1
  R=$?
  echo "$T exit $R :: $(grep -E 'HARNESS EXIT|BUILD FAILED' "$S/all/$T.txt" | tail -1)"
done
for pair in "PanelProof STATUS" "PanelProof SETTINGS" "PlacementProof DIAL" "PlacementProof WHEEL" "PasteProof PASTE" "PasteProof MARKDOWN" "PasteProof CARD" "BitmapGateProof LAUNCH"; do
  set -- $pair
  sh "$S/run_harness.sh" "$1" "$2" > "$S/all/$1-NEG-$2.txt" 2>&1
  echo "NEGATIVE $1 $2 exit $? :: $(grep -E 'HARNESS EXIT|BUILD FAILED|checks,' "$S/all/$1-NEG-$2.txt" | tr '\n' ' ')"
done
