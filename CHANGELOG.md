# Changelog

## [1.1.0] - 2026-12-23
### Added
- Games and mods can be added in the page. In 1.0.0 only the sample could be used.
- Several games, rules with version ranges, sorting by rules, a choice for single files, line-by-line comparison, a file check and an operation history.
- `.mvpack` profiles with a checksum. They replace the `.mvprofile.json` export.
- Recovery after a crash: an unfinished change is undone at the next start.
- The local server only answers the browser that ModVault opened.
- Hard links for large files on the same drive.
- The package contains the .NET runtime, and the vault folder can be moved.

### Fixed
- A backup from an earlier restore could replace a file from a later game update.
- Restoring was not all or nothing: a locked file left a mixture of mod and original files.
- Files edited after they were applied were overwritten without a copy.
- A missing game folder was silently created.
- Archives with duplicate names, names ending in a dot or space, or names such as `nul.tar.gz` were accepted.
- Moving a mod up or down could have no effect.
- Deleting a mod left its files in the vault.
- Read-only game files could not be replaced or restored. They can now, and stay read-only.
- A mod could be deleted while it was being applied, and the same folder or the sample could be added twice at the same moment.
- Values of a wrong kind in a request gave an internal error, and `HEAD` requests were never answered.
- A requirement such as `SkyUI 5` or `DX11` was read as a name and a version, even if a mod had exactly that name.

## [1.0.0] - 2026-12-23
### Added
- `ModVault.Core`: SQLite WAL catalog (`ModVaultDatabase`), `SafeZipExtractor` (Zip Slip, reserved name, entry count, and zip bomb guards), `DeploymentEngine` (load-order conflict resolution, dependency/incompatibility checks, automatic SHA-256 vanilla backups, verified rollback, and `.mvprofile.json` manifest export).
- `ModVault.App`: Hardened `127.0.0.1` HTTP server and Armory Forge UI (EN/TR, Dark/Light, SVG logo/icon).
- `ModVault.Tests`: xUnit suite verifying Zip Slip blocking, conflict resolution, vanilla backup & byte-exact rollback in isolated directories, and HTTP security.
- Portable build & smoke test script (`scripts/package.ps1`) and GitHub Actions CI.
