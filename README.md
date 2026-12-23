# ModVault

An offline mod manager for Windows games. It installs mods from ZIP archives, shows which mods change the same file, and puts the original game files back when you ask.

[Türkçe](README.tr.md) · [User guide](docs/USER_GUIDE.md) · [Changelog](CHANGELOG.md)

![Two mods that change the same files, in the dark theme](docs/screenshots/modvault-dark-en.png)

## What it does

- **Keeps the original files.** Before a mod replaces a game file, ModVault copies the original and checks the copy with SHA-256. *Restore original game* puts everything back.
- **All or nothing.** Every change is written down before the first file is touched. If a file is locked, the disk is full or the program is closed halfway, the change is undone, at the latest when ModVault starts again.
- **Shows conflicts.** When several mods contain the same file, the lower one in the list wins. You can choose another mod for a single file and compare text files line by line.
- **Knows rules.** A mod can require another mod (`Core Framework >=1.2.0`), load after it, or be marked as not working with it. ModVault can sort the list by these rules and reports what is missing.
- **Respects your edits.** If you or the game changed a mod file after it was applied, that version is kept in the vault before it is replaced.
- **Refuses unsafe archives:** paths that leave the folder, Windows device names, duplicate names and archives that unpack to more than 4 GB.
- **Shares profiles, not mods.** A `.mvpack` file holds the order, rules and choices, but no mod files.
- English and Turkish, dark and light theme. No account, no telemetry, no internet connection.

![Comparing one settings file from two mods](docs/screenshots/modvault-compare-en.png)

## Install

1. Download `ModVault-v1.1.0-win-x64-portable.zip` from the [releases page](https://github.com/zaferaltun05/mod-vault/releases) and unpack it to a folder you can write to.
2. Start `ModVault.exe`. It opens a page in your browser. The page is only reachable from your computer, and only with the key in the address that ModVault opens.

Windows 10 or 11, 64-bit. The .NET runtime is included. The program is not code-signed, so Windows SmartScreen may warn you; compare the ZIP with `SHA256SUMS.txt`:

```powershell
Get-FileHash .\ModVault-v1.1.0-win-x64-portable.zip -Algorithm SHA256
```

## Options

```text
ModVault.exe [--port N] [--vault FOLDER] [--no-browser] [--seed-sample] [--self-check] [--version]
```

Mods and backups are stored in the `vault` folder next to the program. The whole folder can be moved. Do not delete it while mods are applied: it holds your original game files.

## Build and test

Requires the .NET 10 SDK. The browser test also needs Node.js 22.15 or newer and Edge or Chrome.

```powershell
dotnet test -c Release
node scripts/ui-e2e.mjs
powershell -ExecutionPolicy Bypass -File scripts/package.ps1 -SmokeTest
```

## Limits

Only `.zip` archives. No plugin lists such as `plugins.txt`, no script extenders, no downloads from mod sites. Tested with generated game folders, not with a commercial game. See [Known limitations](docs/KNOWN_LIMITATIONS.md).

## How it was made

ModVault was developed with AI coding agents (Claude Code and Antigravity) under human direction. The tests in this repository are the evidence for what it does; [docs/REVIEW.md](docs/REVIEW.md) lists the faults that reviews found.

[MIT license](LICENSE) · [Third-party notices](THIRD_PARTY_NOTICES.md) · [Security](SECURITY.md) · [Contributing](CONTRIBUTING.md)
