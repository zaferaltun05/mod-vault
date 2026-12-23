# Known limitations

- Only `.zip` archives up to 2 GB, unpacked up to 4 GB. No `.7z` or `.rar`.
- ModVault copies files. It does not manage plugin lists, script extenders or load order files of particular games.
- A mod is updated by deleting it and adding the new archive; its rules have to be entered again.
- Empty folders that a mod created stay in the game folder.
- The page has no password. Other programs and other accounts on the same computer can reach it while ModVault runs.
- A game that rewrites a large hard-linked file in place would change the stored mod too. Settings, text and data files are therefore always copied, and *Check files* finds any difference.
- Not tested: commercial games, Windows 10, network drives, power loss (only a simulated stop between two files), screen readers.
- The program is not code-signed.
