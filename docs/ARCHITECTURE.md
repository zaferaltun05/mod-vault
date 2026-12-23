# ModVault — Architecture

## Solution Layout
- `src/ModVault.Core` (`net10.0`):
  - `SafeZipExtractor`: Pre-validates every ZIP entry against Zip Slip, rooted paths, Windows reserved names, entry-count limits, and decompressed byte limits before writing to staging.
  - `ModVaultDatabase`: SQLite WAL catalog (`games`, `mods`, `mod_files`, `vanilla_backups`, `deployment_journal`).
  - `DeploymentEngine`: Deterministic load-order conflict resolver (higher priority wins), dependency/incompatibility validator, vanilla pre-overwrite backup + SHA-256 verification, journal-driven rollback, and `.mvprofile.json` manifest export.
- `src/ModVault.App` (`net10.0`): Hardened `127.0.0.1` HTTP server and Armory Forge UI (`wwwroot/`).
- `tests/ModVault.Tests`: xUnit tests in isolated temporary directories.
