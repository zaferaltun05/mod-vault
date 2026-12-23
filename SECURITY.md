# Security

Please report a vulnerability privately with GitHub's *Report a vulnerability* button on the Security tab, not in a public issue. Only the latest version is supported.

## What ModVault protects against

- Archives that try to write outside their folder, use Windows device names, contain a name twice or unpack to an enormous size.
- Web pages that try to use the local server: requests with a foreign `Host` or `Origin` are refused, and the page may not be framed or load foreign scripts.
- Losing game files: see [Architecture](docs/ARCHITECTURE.md).

## What it does not protect against

- The content of mods. A DLL or script in a mod runs with the game. Only install mods from sources you trust.
- Programs and accounts on the same computer: the server listens on `127.0.0.1` without a password.
