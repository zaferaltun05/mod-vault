# ModVault — User Guide

## Starting ModVault
```powershell
dotnet run --project src/ModVault.App/ModVault.App.csproj -- --port 43250 --seed-sample
```
Open `http://127.0.0.1:43250` in your browser.

## Workflows
1. **Load Order & Conflicts:** Use ▲ / ▼ to adjust mod priority (higher number wins file conflicts) and ON / OFF to toggle mods.
2. **Deploy Profile:** Click **Deploy Profile** to back up untouched vanilla files with SHA-256 hashes and apply active mods.
3. **Rollback to Vanilla:** Click **Rollback to Vanilla** to remove all deployed mod files and restore verified vanilla files byte-for-byte.
4. **Export Manifest:** Click **Export .mvprofile.json** to share your load order and SHA-256 hashes without redistributing mod binaries.
