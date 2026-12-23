# Security Policy

- ModVault binds strictly to `127.0.0.1` (loopback only) with `Host`, `Origin` (`403`), and `Content-Type: application/json` (`415`) checks.
- All untrusted `.zip` archives are pre-validated for Zip Slip traversal, rooted paths, Windows reserved names, entry-count limits, and decompressed byte ceilings before extraction.
- Vanilla backups are SHA-256 verified before rollback restoration.
