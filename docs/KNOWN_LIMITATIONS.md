# ModVault — Known Limitations

- **Archive Formats:** v1.0.0 supports `.zip` archives via built-in .NET `System.IO.Compression` with zero external archive dependencies. `.7z` and `.rar` support (via `SharpCompress`) is planned for v1.1.0.
- **Deployment Mode:** v1.0.0 uses safe verified file copy + SQLite deployment journal; NTFS `CreateHardLinkW` optimization is planned for v1.1.0.
- **Live Game Testing:** All deployment, conflict resolution, and vanilla rollback tests run in isolated temporary directories and were not executed against real installed games on this machine.
