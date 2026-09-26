#!/bin/sh
# Stage 1 final pass: app built from a deleted bin\x64 with --no-incremental,
# every harness fresh, then the four negative controls fresh.
WT="/c/Users/irony/Downloads/Quill Gem - Fable/Quill/.claude/worktrees/screen-defects-26"
S="$WT/scratchpad/stage1"
rm -rf "$WT/src/Quill/bin/x64"
dotnet build "$WT/src/Quill/Quill.csproj" -c Debug -p:Platform=x64 --no-incremental -nologo > "$S/build-final.log" 2>&1
echo "APP BUILD exit $? :: $(grep -E 'Warning\(s\)|Error\(s\)' "$S/build-final.log" | tr '\n' ' ')"
sh "$S/run_all.sh"
for pair in "PanelProof STATUS" "PanelProof SETTINGS" "PlacementProof DIAL" "PlacementProof WHEEL"; do
  set -- $pair
  sh "$S/run_harness.sh" "$1" "$2" > "$S/all/$1-NEG-$2.txt" 2>&1
  echo "NEGATIVE $1 $2 exit $? :: $(grep -E 'HARNESS EXIT|BUILD FAILED' "$S/all/$1-NEG-$2.txt" | tail -1)"
done
