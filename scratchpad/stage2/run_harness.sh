#!/bin/sh
# Stage 2: build a harness from FRESH output and run it.
#   run_harness.sh <ToolName> [Negative]
# Deletes the tool's bin/ and obj/ first so nothing stale is run, builds it in
# Release (a build failure exits 2 and says BUILD FAILED, so it can never be
# mistaken for a failing check), then runs the fresh exe and reports its exit.
WT="/c/Users/irony/Downloads/Quill Gem - Fable/Quill/.claude/worktrees/screen-defects-26"
TOOL="$1"
NEG="$2"
DIR="$WT/tools/$TOOL"
LOG="$WT/scratchpad/stage2/build-$TOOL${NEG:+-$NEG}.log"
rm -rf "$DIR/bin" "$DIR/obj"
if [ -n "$NEG" ]; then
  dotnet build "$DIR/$TOOL.csproj" -c Release -p:Negative="$NEG" -nologo -v q > "$LOG" 2>&1
else
  dotnet build "$DIR/$TOOL.csproj" -c Release -nologo -v q > "$LOG" 2>&1
fi
B=$?
if [ $B -ne 0 ]; then
  echo "BUILD FAILED ($B) for $TOOL $NEG - this is NOT a check result"
  grep -E "error" "$LOG" | sort -u | head -20
  exit 2
fi
EXE=$(find "$DIR/bin/Release" -name "$TOOL.exe" | head -1)
echo "built fresh: $EXE"
"$EXE"
R=$?
echo "HARNESS EXIT: $R ($TOOL ${NEG:-positive})"
exit $R
