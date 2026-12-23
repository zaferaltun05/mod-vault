# Architecture

- `src/ModVault.Core`: all rules and file work, without any user interface.
  - `SafeZipExtractor` checks every entry before the first byte is written and limits the unpacked size while writing.
  - `DependencyResolver` reads version ranges, sorts by rules and finds circles.
  - `DeploymentEngine` changes the game folder.
  - `ModVaultDatabase` (SQLite, WAL) stores games, mods, choices and the operation log.
  - `ProfilePackService` reads and writes `.mvpack`.
- `src/ModVault.App`: an HTTP server on `127.0.0.1` and the page in `wwwroot`, written without a framework or a build step.
- `tests/ModVault.Tests`: xUnit. `scripts/ui-e2e.mjs`: the page in a real browser.

## How a change is made safe

Applying and restoring are the same operation with a different target: "these mod files" or "none".

1. Read the game folder and copy every file that will change: originals to `vanilla_backups`, edited mod files to `displaced`, the rest to `tx_undo`. Each copy is verified.
2. Store the operation as `InProgress`, with the undo copy of every step, in one database transaction.
3. Change the files. Each one is written under a temporary name and then renamed, so a file is never half written. Renaming also matters for hard links: writing into a linked file would change the stored mod.
4. Store the new file list, the backups and `Committed` in one database transaction.

A failure in step 3 undoes the steps in reverse order. After a crash the same happens at the next start. If a file cannot be put back because it is in use, the operation stays `InProgress`, and nothing else is allowed until it is undone.

A backup is only valid while a mod file is in its place. It is deleted after a restore, so an old backup can never replace a file from a later game update.

## Paths

Paths inside the vault are stored relative to it, so a portable folder can be moved. Vaults of version 1.0 stored full paths; those are still found after a move.
