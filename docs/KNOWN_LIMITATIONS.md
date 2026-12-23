# Known limitations

- Only `.zip` archives up to 2 GB, unpacked up to 4 GB. No `.7z` or `.rar`.
- ModVault copies files. It does not manage plugin lists, script extenders or load order files of particular games.
- A mod is updated by deleting it and adding the new archive; its rules have to be entered again.
- A `.mvpack` profile finds mods by name. It does not check whether your version or archive is the same as that of the person who made it.
- `SkyUI 5` in a rule means the mod with that name if you have one, otherwise SkyUI in version 5.
- Empty folders that a mod created stay in the game folder.
- A game that rewrites a large hard-linked file in place would change the stored mod too. Settings, text and data files are therefore always copied, and *Check files* finds any difference.
- Not tested: commercial games, Windows 10, network drives, power loss (only a simulated stop between two files), screen readers.
- The program is not code-signed.
