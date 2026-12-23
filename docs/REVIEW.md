# Review

## 1.1.0, 2026-12-23

Written by `claude-1`. Antigravity read the code of `ba0e599` independently, without running it, and **refused the release** (83 of 100). `claude-1` checked each finding with a test on the old code and fixed the ones below before the release. The fixes themselves have not been reviewed by a second agent yet.

| Severity | Finding of the independent review | Now |
|---|---|---|
| Medium | Read-only game files stopped applying, restoring and undoing | Replaced and restored; the flag is kept |
| Medium | Deleting a mod, adding a game, sorting and adding the sample could run in the middle of another change | They wait for each other |
| Medium | Names ending in digits (`SkyUI 5`, `DX11`) were read as name and version | Existing names come first; a bare version needs a space or `@` |
| Low | Every error while sorting was shown as a circle of rules | Own error code |
| Low | An answer that is not JSON showed a raw script error | Shows the HTTP status |
| Low | A copied 1.0.0 vault went on using the files of the original | Files in the own folder come first |
| Low | A `.mvpack` with another version of a mod is applied without a hint | Not changed; listed in [Known limitations](KNOWN_LIMITATIONS.md) |

The tests are in `ReviewFindingsTests.cs`. Results with the fixes: `dotnet test -c Release` 119/119; `node scripts/ui-e2e.mjs` 24 checks.

## Faults found by the author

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

Results before the independent review: `dotnet test -c Release` 101/101; `node scripts/ui-e2e.mjs` 24 checks in Edge, also with the program from the package.

## 1.0.0

Reviewed by its author only; the review did not find that the page could not add games or mods.
