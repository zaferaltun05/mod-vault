# Contributing

1. Keep ModVault offline. No downloads from mod sites, no memory changes, nothing that avoids anti-cheat or copy protection.
2. A change to file handling needs a test that fails without it. Look at `DataSafetyTests.cs`.
3. Tests work in temporary folders and never touch an installed game.
4. Every text exists in `en.json` and `tr.json`.
5. Before a pull request, run `dotnet test -c Release` and `node scripts/ui-e2e.mjs`.
