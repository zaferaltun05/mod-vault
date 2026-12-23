namespace ModVault.Core;

public sealed class DeploymentEngine
{
    private readonly ModVaultDatabase _db;
    private readonly string _vaultRoot;

    public DeploymentEngine(ModVaultDatabase db, string vaultRoot)
    {
        _db = db;
        _vaultRoot = Path.GetFullPath(vaultRoot);
        Directory.CreateDirectory(Path.Combine(_vaultRoot, "staging"));
        Directory.CreateDirectory(Path.Combine(_vaultRoot, "vanilla_backups"));
    }

    public ModEntry ImportModZip(
        string gameId,
        string modName,
        string version,
        string zipPath,
        string category = "General",
        string requiresMod = "",
        string conflictsWith = "")
    {
        _ = _db.GetGame(gameId) ?? throw new KeyNotFoundException($"Game '{gameId}' not found.");
        var sha = SafeZipExtractor.ComputeFileSha256(zipPath);
        var stagingDir = Path.Combine(_vaultRoot, "staging", $"{gameId}_{Guid.NewGuid():N}"[..24]);
        var files = SafeZipExtractor.ExtractSafeZip(zipPath, stagingDir);
        return _db.InsertMod(gameId, modName, version, category, requiresMod, conflictsWith, stagingDir, sha, files);
    }

    public DeploymentPlan BuildPlan(string gameId)
    {
        var game = _db.GetGame(gameId) ?? throw new KeyNotFoundException($"Game '{gameId}' not found.");
        var activeMods = _db.ListMods(gameId).Where(m => m.Enabled).OrderBy(m => m.LoadOrder).ToList();
        var activeNames = new HashSet<string>(activeMods.Select(m => m.Name), StringComparer.OrdinalIgnoreCase);

        var warnings = new List<DependencyWarning>();
        foreach (var m in activeMods)
        {
            if (!string.IsNullOrWhiteSpace(m.RequiresMod) && !activeNames.Contains(m.RequiresMod))
                warnings.Add(new DependencyWarning(m.Name, "Error", $"Missing required dependency: '{m.RequiresMod}'."));
            if (!string.IsNullOrWhiteSpace(m.ConflictsWith) && activeNames.Contains(m.ConflictsWith))
                warnings.Add(new DependencyWarning(m.Name, "Warning", $"Declared incompatible with active mod: '{m.ConflictsWith}'."));
        }

        // Higher LoadOrder wins file conflicts (later in ascending order overwrites earlier)
        var claims = new Dictionary<string, List<ModEntry>>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in activeMods)
        {
            foreach (var f in _db.GetModFiles(m.Id))
            {
                if (!claims.TryGetValue(f.RelativePath, out var list))
                {
                    list = [];
                    claims[f.RelativePath] = list;
                }
                list.Add(m);
            }
        }

        var conflicts = new List<FileConflict>();
        foreach (var (rel, mods) in claims.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (mods.Count > 1)
            {
                var winner = mods[^1];
                conflicts.Add(new FileConflict(rel, winner.Id, winner.Name, mods.Select(x => x.Name).ToList()));
            }
        }

        var journal = _db.GetDeploymentJournal(gameId);
        var vanilla = _db.GetVanillaBackups(gameId);
        var vanillaToBackup = 0;
        if (Directory.Exists(game.GameDataDir))
        {
            foreach (var rel in claims.Keys)
            {
                var live = SafeZipExtractor.ResolveSafeChildPath(game.GameDataDir, rel);
                if (File.Exists(live) && !journal.ContainsKey(rel) && !vanilla.ContainsKey(rel))
                    vanillaToBackup++;
            }
        }

        return new DeploymentPlan(gameId, activeMods.Count, claims.Count, vanillaToBackup, conflicts, warnings);
    }

    public DeployResult Deploy(string gameId)
    {
        var game = _db.GetGame(gameId) ?? throw new KeyNotFoundException($"Game '{gameId}' not found.");
        Directory.CreateDirectory(game.GameDataDir);

        var activeMods = _db.ListMods(gameId).Where(m => m.Enabled).OrderBy(m => m.LoadOrder).ToList();
        var winners = new Dictionary<string, (ModEntry Mod, ModFileRecord File)>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in activeMods)
        {
            foreach (var f in _db.GetModFiles(m.Id))
                winners[f.RelativePath] = (m, f);
        }

        var journal = _db.GetDeploymentJournal(gameId);
        var vanilla = _db.GetVanillaBackups(gameId);
        var backupRoot = Path.Combine(_vaultRoot, "vanilla_backups", gameId);
        Directory.CreateDirectory(backupRoot);

        // 1. Back up untouched vanilla files BEFORE overwriting
        int backedUp = 0;
        foreach (var rel in winners.Keys)
        {
            var livePath = SafeZipExtractor.ResolveSafeChildPath(game.GameDataDir, rel);
            if (File.Exists(livePath) && !journal.ContainsKey(rel) && !vanilla.ContainsKey(rel))
            {
                var sha = SafeZipExtractor.ComputeFileSha256(livePath);
                var bPath = SafeZipExtractor.ResolveSafeChildPath(backupRoot, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(bPath)!);
                File.Copy(livePath, bPath, overwrite: true);
                _db.RecordVanillaBackup(gameId, rel, bPath, sha);
                vanilla[rel] = (bPath, sha);
                backedUp++;
            }
        }

        // 2. Purge stale deployed files no longer in winners (restore vanilla if backed up)
        int removed = 0;
        foreach (var oldRel in journal.Keys)
        {
            if (winners.ContainsKey(oldRel)) continue;
            var livePath = SafeZipExtractor.ResolveSafeChildPath(game.GameDataDir, oldRel);
            if (vanilla.TryGetValue(oldRel, out var vb) && File.Exists(vb.BackupPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(livePath)!);
                File.Copy(vb.BackupPath, livePath, overwrite: true);
            }
            else if (File.Exists(livePath))
            {
                File.Delete(livePath);
            }
            removed++;
        }

        // 3. Deploy winning files & record SHA-256 in deployment_journal
        var newJournal = new List<(string RelPath, string ModId, string Sha256)>();
        foreach (var (rel, (mod, mf)) in winners)
        {
            var staged = SafeZipExtractor.ResolveSafeChildPath(mod.StagingDir, rel);
            var target = SafeZipExtractor.ResolveSafeChildPath(game.GameDataDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(staged, target, overwrite: true);
            newJournal.Add((rel, mod.Id, mf.Sha256));
        }

        _db.ReplaceDeploymentJournal(gameId, newJournal);
        return new DeployResult(true, newJournal.Count, backedUp, removed,
            $"Deployed {newJournal.Count} file(s); backed up {backedUp} vanilla file(s).");
    }

    public RollbackResult RollbackToVanilla(string gameId)
    {
        var game = _db.GetGame(gameId) ?? throw new KeyNotFoundException($"Game '{gameId}' not found.");
        var journal = _db.GetDeploymentJournal(gameId);
        var vanilla = _db.GetVanillaBackups(gameId);

        int removed = 0;
        int restored = 0;

        foreach (var rel in journal.Keys)
        {
            var livePath = SafeZipExtractor.ResolveSafeChildPath(game.GameDataDir, rel);
            if (File.Exists(livePath))
            {
                File.Delete(livePath);
                removed++;
            }
        }

        foreach (var (rel, (backupPath, expectedSha)) in vanilla)
        {
            if (!File.Exists(backupPath))
                return new RollbackResult(false, removed, restored, $"Missing vanilla backup file for '{rel}'.");
            var actualSha = SafeZipExtractor.ComputeFileSha256(backupPath);
            if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
                return new RollbackResult(false, removed, restored, $"Vanilla backup SHA-256 mismatch for '{rel}'.");

            var livePath = SafeZipExtractor.ResolveSafeChildPath(game.GameDataDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(livePath)!);
            File.Copy(backupPath, livePath, overwrite: true);
            restored++;
        }

        _db.ReplaceDeploymentJournal(gameId, []);
        return new RollbackResult(true, removed, restored,
            $"Rolled back cleanly: removed {removed} mod file(s), restored {restored} SHA-256 verified vanilla file(s).");
    }

    public object ExportProfileManifest(string gameId)
    {
        var game = _db.GetGame(gameId) ?? throw new KeyNotFoundException($"Game '{gameId}' not found.");
        var mods = _db.ListMods(gameId);
        return new
        {
            format = "mvprofile.v1",
            gameName = game.Name,
            profileName = game.ProfileName,
            exportedUtc = DateTime.UtcNow.ToString("O"),
            note = "Manifest only — contains no copyrighted mod binaries.",
            mods = mods.Select(m => new
            {
                m.Name,
                m.Version,
                m.Enabled,
                m.LoadOrder,
                m.RequiresMod,
                m.ConflictsWith,
                m.ArchiveSha256
            })
        };
    }
}
