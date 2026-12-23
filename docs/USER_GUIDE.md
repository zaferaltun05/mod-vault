# User guide

## First steps

1. **Add game.** Enter a name and the full path of the folder that mods are copied into, usually `Data` or `Mods` inside the game folder. Drive roots, the Windows folder and folders of other games in ModVault are refused.
2. **Add mod.** Choose a ZIP archive. Name and version are taken from the file name and can be changed. If everything in the archive is inside one extra folder, tick *Leave out the top folder*.
3. **Apply mods.** Copies the files of all active mods into the game. Close the game first.
4. **Restore original game.** Removes every mod file and puts the originals back.

Changing the order, switching a mod off or choosing a file only takes effect after *Apply mods*.

To look around without a game, use *Try with sample data*. It works in ModVault's own folder.

## Conflicts

The right side lists files that several active mods contain. The mod lower in the list wins. Choose another mod in the drop-down list to decide for one file. *Compare* shows two versions side by side, including the original.

## Rules

Open *Rules* on a mod. Separate several mods with a semicolon.

| Field | Example |
|---|---|
| Requires | `Core Framework >=1.2.0; Font Pack` |
| Load after | `HD Textures Pack` |
| Does not work with | `Old HUD` |

A mod name may end in a number: if a mod is called `SkyUI 5`, the rule `SkyUI 5` means that mod. Version ranges: `>=1.2.0`, `<2.0.0`, `^1.2.0` (below 2.0.0), `~1.2.0` (below 1.3.0), `1.2.0`, and combinations such as `>=1.0.0 <2.0.0`. Broken rules are shown but do not stop you, except for rules that form a circle.

## When something goes wrong

- **"Nothing was changed"**: a file was in use. Close the game and try again.
- **The program or Windows stopped halfway**: start ModVault again. It undoes the unfinished change first.
- **The game was updated while mods were applied**: *Check files* lists what changed. Restore the original game, let the game launcher repair its files, then apply the mods again. The files that the update wrote are kept in `vault/displaced`.
- **"The kept original is damaged"**: let the game launcher repair the game. ModVault recognises the original file and continues.

## Where things are

`vault/staging` holds the mods, `vault/vanilla_backups` the original files, `vault/displaced` files that were edited after they were applied, `vault/modvault.db` the list. Large files that games do not rewrite are hard links to `staging`, so they need no extra space on the same drive.
