# Contributing to ModVault

1. Keep ModVault strictly offline and ethical: zero external mod-site APIs, zero memory injection, zero anti-cheat or DRM circumvention.
2. Always run tests in isolated temporary directories (`Path.GetTempPath()`), never touching real game installations.
3. Run `dotnet test ModVault.sln -c Release` before submitting changes.
4. Keep `en.json` and `tr.json` locale keys 100% synchronized.
