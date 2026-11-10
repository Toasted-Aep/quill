# SyncSim, stage 0

Sync stage 0 of `docs/design/sync-v2.md` (section 12): the `tools/SyncSim` harness, its LegacyDevice driver, and the acceptance tests of section 14.3 written against today's code. No product change: nothing under `src/` is touched.

## What the harness is

A headless console project in the pattern of `tools/LayerRoundTrip` and `tools/DataSafetyProof`. No WinUI, no window, no mouse. It builds with `dotnet build tools/SyncSim/SyncSim.csproj -c Debug -p:Platform=x64`.

It compiles:

- the real `NoteModels.cs`, `LayerModels.cs` and `UndoRedo.cs` from `src/Quill`, with `<Compile Include>`, so a simulated user draws, erases and undoes through the same classes and the real undo actions the app uses;
- a frozen copy of today's sync code in `tools/SyncSim/Legacy` (`SyncLog.cs`, `LibraryStore.cs`, `DataSafety.cs`) under the namespace `SyncSim.Legacy`. The only edit is the namespace line. `Legacy/FROZEN.txt` records the source commit (8864285) and the SHA-256 of each file, and row FROZEN-1 checks them. It is a copy so that the stage 1 hotfixes can land in `src/Quill/Services/SyncLog.cs` without moving the baseline these rows were written against.

| File | What it is |
| --- | --- |
| `Sim/Guard.cs` | The safety rule. The harness touches only a fresh folder under `%TEMP%\quill-syncsim` and throws on any path outside it, and on any path under the owner's folders. |
| `Sim/World.cs` | The world: virtual clock, scheduler, action log, quiescence. All ids come from the seed. The `Scheduler` event queue provides delay modeling for stage 2; stage 0 drives actions directly. |
| `Sim/SimCloud.cs` | The sync-client model: whole-file versions, conflict copies in four profiles (OneDrive, Dropbox, Syncthing, Google Drive), deletes, growing-prefix delivery for Dropbox and Syncthing. |
| `Sim/LegacyStatics.cs` | The legacy code is two static classes, one device per process. This swaps every static field per device, so several devices run in one process. A crash or reinstall gives a device pristine statics. |
| `Sim/LegacyDevice.cs` | A device running the frozen code, with a stand-in for what `MainWindow` does around it (`BeginLibraryLoadAsync`, `SaveNow`, `RunForeignMerge`), and the user actions. |
| `Sim/Oracle.cs` | The section 14.2 oracle for the legacy build. |
| `Scenarios/Ctx.cs`, `Tests.cs` | The fixed-seed scenarios. |
| `Scenarios/Soak.cs` | The randomized soak. |
| `Scenarios/Table.cs` | The table of expected results. |

Isolation: every device gets `QUILL_DATA_FOLDER` pointing at its own folder under the scratch root (this is how the app marks an isolated instance, and it also moves settings.json and SyncLog's `deviceid.txt` and `synccursors.json` inside it). Entering a device asserts that the data folder, the anchor and SyncLog's state folder are inside the scratch root. The scratch folder is removed at the end.

## Results and expectations

Every row of `Scenarios/Table.cs` has an expected outcome. The harness prints:

- `PASS`: the row passes and was expected to.
- `XFAIL`: the row fails, was expected to, and breaks on exactly the checks the table lists.
- `FAIL`: anything else, in either direction. A known defect that gets fixed prints `FAIL ... got PASS (a known defect did not show)` until its row is flipped in the table. A known defect that starts breaking differently prints `FAIL` too.

The process exits 0 only when every row matches. The bare word FAIL is never printed for an expected failure.
Summary line format: `results: <P> PASS, <X> XFAIL, 0 unexpected`. Gate scripts must check exit code 0 (`$LASTEXITCODE -eq 0`) or match whole-word `^FAIL\b`, never a substring match on `FAIL` (which matches `XFAIL`).

Check ids: `conv` devices do not end byte-identical; `lost` an acknowledged edit is missing; `resurrect` erased data is alive; `detached` the open page left the tree; `trash`, `undo`, `move`, `d3paper`, `remotetext`, `phantom`, `readable` are scenario-specific.

### Table of expected results (today's code)

Reference column: A = `docs/design/data-safety-audit.md` finding, S = `docs/design/sync-v2.md` section 2 problem or defect.

| Row | What it tests | Expected | Breaks on | Reference |
| --- | --- | --- | --- | --- |
| FROZEN-1 | Legacy copy matches FROZEN.txt | PASS | | |
| BL-01 .. BL-08 | baselines: add, container delete, rename and new containers, settled world, disjoint edits, clean restart, three devices, trash and restore | PASS | | |
| AT-01 | A erases S, B ends without S | XFAIL | conv, resurrect | A6, S problems 1-2 |
| AT-01b | element op read before its page's op, after compaction | XFAIL | conv, lost | S D5 |
| AT-01c | DeleteBeforeCreate: a parentless tombstone arrives before its page (M01) | XFAIL | conv, resurrect | S 14.3, M01 |
| AT-02a | partial erase, no double ink | XFAIL | conv, resurrect | A6 |
| AT-02b | partial erase vs offline move | XFAIL | resurrect | A6 |
| AT-02c | erase and undo vs offline move | XFAIL | conv, lost | S problem 5 |
| AT-03 | fresh device joins after 200 draws and 100 erases | XFAIL | conv, resurrect | A6 |
| AT-04 | reinstall (deviceid.txt, synccursors.json deleted) | XFAIL | resurrect | A6 |
| AT-05 | move a page, peer deletes the section | XFAIL | lost, trash | A19, S problem 3 |
| AT-06a | unsaved stroke move survives a merge | XFAIL | conv, lost | A19, S problem 4 |
| AT-06b | typed text survives a merge (legacy variant) | PASS | | |
| AT-06c | remote typed text not overwritten | XFAIL | remotetext | S D7, problem 5 |
| AT-07a-d | concurrent stroke moves, shape recolours, text bodies, page renames converge | XFAIL | conv | A19, S problem 5 |
| AT-08.1 | crash before the save | PASS | | |
| AT-08.2 | crash after the append, before library.json | XFAIL | conv | S D2 |
| AT-08.3a, b | power cut, torn and zero-filled append | XFAIL | conv, lost | A19, S problem 6 |
| AT-08.4 | crash between append and cursor write | XFAIL | conv, lost | S problem 6, D1 |
| AT-08.5 | crash after a clean save | PASS | | |
| AT-09 | torn tail, restart, new device | XFAIL | conv, lost | A19 |
| AT-10a-d | conflict copy of the device's own log, four profiles | XFAIL | resurrect | A6, S problem 9 |
| AT-11 | peer deletes the open page | XFAIL | detached, lost | A19, S problem 8 |
| AT-12 | undo survives a merge | XFAIL | undo | A19 |
| AT-19 | lost synccursors.json, counter restarts | XFAIL | conv, lost | S D1 |
| AT-20a | garbled middle line | PASS | | |
| AT-20b | log rolled back, then grown | XFAIL | conv, lost | S problem 6 |
| AT-20c | sharing violation, retried | PASS | | |
| AT-24 | log append fails (file held) | XFAIL | conv, lost | A19, S problem 6 |
| AT-X-trash | a deleted container is in every device's trash | XFAIL | trash | A16 |
| AT-X-d3 | a page's paper reaches the peer | XFAIL | d3paper | S D3 |
| AT-X-move | a page move reaches the peer | XFAIL | conv, move | S problem 3 |
| SOAK-DET | same seeds, same final state | PASS | | |
| SOAK-SAFE | soak of actions today's build must get right | PASS | | |
| SOAK-FULL | soak of every action the audit calls broken | XFAIL | soak | all of the above |

### The soak

`SyncSim --soak N` runs N seeds of each soak (default 150; `--soak 0` skips all soak rows to run only the deterministic suite). A seed fixes the cloud profile, the number of devices and the whole schedule.

- FULL soak exercises its broken actions on ~30% of steps (>99.7% of seeds execute at least one broken action). A seed that hits an `IOException` is retried once in a fresh folder (`-r2`); retries are counted, printed, and a seed failing twice or needing multiple retries fails SOAK-SAFE.

- SAFE: new elements, edits to a device's own elements, new pages and renames of its own pages, saves, merges after a save, whole-file deliveries, clean restarts, two devices. Today's build must satisfy the oracle on every seed; this half shows the simulator does not cry wolf. 600 seeds ran clean in 103 s.
- FULL: also erases and partial erases, edits to other devices' elements, page deletes and moves, unflushed typing, merges over unsaved edits, torn and zero-filled tails, three devices. Some seeds must break, none may throw. 600 seeds: 251 violating (conv 220, lost 80, resurrect 183), 0 exceptions, 93 s.

A soak seed that ends in an IOException (a file lock from a scanner or another build on the same PC) is retried once and the retry is noted in the output; any other exception, or a second failure, fails the row. One such exception was seen once, in a run that overlapped a build, and did not come back in 5 further runs of 150 seeds (4 of them in parallel).

## Negative controls

`-p:Control=<name>` compiles a mutated copy of one frozen file (written to `obj/mutant`, never the frozen file) with one change. The target fails the build unless the text is found exactly once. A control build prints a banner and the table below it is the unmutated expectation, so the changed rows print FAIL. Run a control with `-o` set to a scratch folder.

| Control | The one-line change | Result |
| --- | --- | --- |
| `fixtomb` | Apply finds an element by id when its tombstone carries no Parent | XFAIL to PASS: AT-01, AT-02a, AT-03, AT-04, AT-10a-d |
| `fixglob` | MergeForeign reads only `oplog.[12 hex].jsonl` | XFAIL to a different failure: AT-10a-d now break on conv only (no resurrect) |
| `fixshadow` | MergeForeign stops rebuilding its shadow from the live model | XFAIL to PASS: AT-06a |
| `plantseen` | MergeForeign re-reads a peer's log from offset 0 | XFAIL to PASS: AT-20b |
| `plantpgdel` | a page tombstone no longer removes the page | PASS to FAIL: BL-02; also moves AT-05, AT-11, AT-X-trash |
| `plantlamp` | OnSaved stops bumping the per-device counter | PASS to FAIL: BL-01, 03, 04, 05, 06, 07, AT-06b, AT-08.5, SOAK-SAFE |
| `plantdelop` | OnSaved never writes a delete op | PASS to FAIL: BL-02; also moves AT-02c, AT-05, AT-11 |
| `planttrash` | DeletePage files the page as a notebook in the trash | PASS to FAIL: BL-08, AT-11, AT-X-trash, SOAK-SAFE |

The two last-named behaviours worth noting: `plantseen` was written as a planted fault and turned out to be an accidental fix of AT-20b; it counts as a fix control. `fixshadow` also leaves the world unsettled in the concurrent-edit rows (noquiesce), which is itself the oracle noticing a changed behaviour.

## Not yet covered, and why

| Design section or test | Why not |
| --- | --- |
| The v2 engine, SimFs durability (14.1), stamps, join, records, projection (4.x) | They do not exist. They are stages 2 and 3. The legacy build uses the real file system under `%TEMP%`; a crash is modelled by truncating or zeroing the unflushed tail by hand (`Tests.Tear`), not by a SimFs layer. |
| Stage1Device, v2 devices | Stage 1 and stage 2 do not exist. The harness has one driver, LegacyDevice. |
| AT-13, AT-14, AT-15, AT-21, AT-28, AT-29 | Purge, rescue, clocks, cloned processes and the live hand-off are v2 concepts. |
| AT-16, AT-17, AT-23, AT-25, AT-26, AT-27 | Migration, the bridge, retirement and the watcher need the v2 importer (stage 4 and later). |
| AT-18 | UI-thread budget needs a generated 60 MB library and the dirty-capture work of stage 10. |
| AT-19 (rollback and restore) | Only its legacy variant (a lost cursor file) is written. The folder rollback to a date needs v2 checkpoints. |
| AT-22 | Dirty capture is stage 10. |
| SimCloud: Files-On-Demand, stale re-uploads, duplicate deliveries, whole-folder rollback | Not needed by a legacy-only world; the rollback case is written by hand in AT-20b. |
| Audit findings 7 and 19's whole-file conflict copies of `library.json` | They concern the whole-file write. The harness gives delivered files an old modification time so the conflict guard does not fire on wall-clock luck. No row asserts on the copies. |
| Planted mutations M01-M28 (14.4) | They name v2 code. The negative controls above do the same job for the legacy code. |
| Sibling order (D4) | Not part of the oracle's equality: the legacy build never syncs it, and including it would make every row fail for one reason. |
| A page's `CreatedTicks` on a peer | A page op carries it but Apply never copies it, so a page created on one device has another `CreatedTicks` on its peers. It is a small defect of its own, left out of the projection so it does not mask the rest. Worth a row when the design decides on it. |

## How to run it

```
dotnet build tools\SyncSim\SyncSim.csproj -c Debug -p:Platform=x64
tools\SyncSim\bin\x64\Debug\net8.0-windows10.0.19041.0\win-x64\SyncSim.exe
```

Options: `--only AT-0` (rows whose id starts with this), `--soak N`, `--list`, `-v` (the checks behind each row). Exit 0 means every result matches the table.

Negative control, for example:

```
dotnet build tools\SyncSim\SyncSim.csproj -c Debug -p:Platform=x64 -p:Control=fixtomb -o %TEMP%\syncsim-fixtomb
%TEMP%\syncsim-fixtomb\SyncSim.exe
```

Never commit the output of a control build, and delete `bin` and `obj` when done: `obj\mutant` holds a mutated copy of a frozen file.
