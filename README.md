# ModVault — Armory Forge

> Offline, account-free game mod manager built with **C# / .NET 10** and **SQLite** — Zip Slip-hardened staging, deterministic load order, file conflict inspector, dependency rules, SHA-256 vanilla file backups, and 1-click rollback.

Türkçe dokümantasyon: [README.tr.md](README.tr.md)

![ModVault Dark UI (English)](docs/screenshots/modvault-dark-en.png)

## Why ModVault?
Extracting mod archives directly into a game folder breaks vanilla installations and hides which mod overwrote which file. **ModVault** manages mods 100% locally with **zero external mod-site APIs, zero accounts, and zero anti-cheat or DRM circumvention**:
- **Hardened Archive Security (`SafeZipExtractor`):** Blocks Zip Slip (`../`), absolute paths, Windows reserved names, entry-count floods, and zip bombs before writing a single byte to staging.
- **Deterministic Load Order & Conflict Inspector:** Clearly lists every colliding relative file path, competing mods, and the exact winning mod based on load order priority.
- **Dependency & Incompatibility Rules:** Flags missing `requires` dependencies and active `conflicts_with` incompatibilities before deployment.
- **Automatic Vanilla Protection & 1-Click Rollback:** Backs up untouched vanilla game files with SHA-256 hashes **before** overwriting them, and restores byte-exact vanilla files on rollback.
- **Manifest-Only Profile Export (`.mvprofile.json`):** Share load orders and SHA-256 archive hashes without redistributing copyrighted mod binaries.
- **Bilingual & Dual Theme:** English (default) and Turkish (`EN` / `TR`), Dark and Light themes.

![ModVault Light UI (Turkish)](docs/screenshots/modvault-light-tr.png)

## Quick Start
```powershell
dotnet build ModVault.sln -c Release
dotnet test ModVault.sln -c Release
dotnet run --project src/ModVault.App/ModVault.App.csproj -- --port 43250 --seed-sample
```

## Packaging & Smoke Test
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/package.ps1 -Version 1.0.0 -SmokeTest
```

## Documentation
- [Architecture](docs/ARCHITECTURE.md)
- [User Guide](docs/USER_GUIDE.md)
- [Known Limitations](docs/KNOWN_LIMITATIONS.md)
- [Publish Checklist](docs/PUBLISH.md)
- [Security Policy](SECURITY.md)
- [Contributing](CONTRIBUTING.md)
- [Changelog](CHANGELOG.md)
- [Third-Party Notices](THIRD_PARTY_NOTICES.md)

## License
[MIT](LICENSE)
