# Review

## 1.1.0, 2026-12-23

Finished and tested by `claude-1`. **An independent review by another agent is still open**, so this version is not approved for release yet.

Faults found in the first draft of 1.1.0. Each has a test in `DataSafetyTests.cs` that failed before the fix.

| Severity | Fault |
|---|---|
| Critical | Switching a mod off wrote the original file through a hard link into the stored mod and destroyed it |
| Critical | After a restore, an old backup could replace a file from a newer game update |
| High | The page could not add a game or a mod; only the sample worked |
| High | A crash during a change was never undone, and mod files could later be taken for originals |
| High | A locked file during a restore left a mixture of mod and original files |
| High | A game that saved its settings damaged the stored mod, which then could not be applied again |
| High | Files edited after they were applied were overwritten without a copy |
| Medium | Any account or program on the computer could use the local server without a key |
| Medium | A shared profile with a very long rule, or one choice in two spellings, could make the page unusable |
| Medium | A missing game folder was created and mods were copied into it |
| Medium | Duplicate names, trailing dots and spaces, and `nul.tar.gz` were accepted in archives |
| Medium | A choice for a file could name a mod without that file |
| Medium | The vault stopped working when its folder was moved |
| Low | Moving a mod could have no effect; deleting it left its files behind |
| Low | After cancelling a question, a quick second answer could be ignored (found by repeating the browser test) |

Results: `dotnet test -c Release` 101/101; `node scripts/ui-e2e.mjs` 23 checks in Edge, repeated 16 times without a failure after the last fix.

## 1.0.0

Reviewed by its author only; the review did not find that the page could not add games or mods.
