# Changelog

## [1.0.0] - 2026-12-23
### Added
- `ModVault.Core`: SQLite WAL catalog (`ModVaultDatabase`), `SafeZipExtractor` (Zip Slip, reserved name, entry count, and zip bomb guards), `DeploymentEngine` (load-order conflict resolution, dependency/incompatibility checks, automatic SHA-256 vanilla backups, verified rollback, and `.mvprofile.json` manifest export).
- `ModVault.App`: Hardened `127.0.0.1` HTTP server and Armory Forge UI (EN/TR, Dark/Light, SVG logo/icon).
- `ModVault.Tests`: xUnit suite verifying Zip Slip blocking, conflict resolution, vanilla backup & byte-exact rollback in isolated directories, and HTTP security.
- Portable build & smoke test script (`scripts/package.ps1`) and GitHub Actions CI.
