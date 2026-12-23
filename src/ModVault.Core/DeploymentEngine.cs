namespace ModVault.Core;

/// <summary>
/// Puts the files of the active mods into the game folder and takes them out again.
/// Every change follows the same path: copy what is there, write the list of steps to the database,
/// change the files, then commit. A failure or a crash at any point is undone from that list.
/// </summary>
public sealed class DeploymentEngine
{
    private const long MaxModBytes = 4L * 1024 * 1024 * 1024;

    private readonly ModVaultDatabase _db;
    private readonly string _vaultRoot;
    private readonly object _gate = new();

    /// <summary>Tests use this to stop a deployment at a chosen file.</summary>
    internal Action<string>? BeforeStep { get; set; }

    internal sealed class SimulatedCrash : Exception;

    /// <summary>Number of interrupted operations that were undone when the engine started.</summary>
    public int RecoveredAtStart { get; }

    public DeploymentEngine(ModVaultDatabase db, string vaultRoot)
    {
        _db = db;
        _vaultRoot = Path.GetFullPath(vaultRoot);
        _db.VaultRoot = _vaultRoot;
        Directory.CreateDirectory(Path.Combine(_vaultRoot, "staging"));
        Directory.CreateDirectory(Path.Combine(_vaultRoot, "vanilla_backups"));

        foreach (var game in _db.ListGames())
        {
            var open = _db.ListUnfinishedTransactions(game.Id).Count;
            if (open > 0 && Recover(game).Count == 0) RecoveredAtStart += open;
        }
    }

    public GameEntry AddGame(string name, string gameDataDir, string profileName = "Default")
    {
        if (string.IsNullOrWhiteSpace(gameDataDir) || !Path.IsPathFullyQualified(gameDataDir.Trim()))
            throw VaultError.Argument("folderNotFull", "Enter the full path of the game folder.");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDataDir.Trim()));
        if (!Directory.Exists(full))
            throw VaultError.Argument("folderMissing", $"The folder does not exist: {full}", full);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (Path.GetPathRoot(full) == full || (windows.Length > 0 && IsSameOrInside(full, windows)))
            throw VaultError.Argument("folderSystem", "A drive root or the Windows folder cannot be used as a game folder.", full);
        if (IsSameOrInside(_vaultRoot, full) || IsSameOrInside(full, _vaultRoot))
            throw VaultError.Argument("folderVault", "The game folder and the ModVault folder must be separate.", full);
        lock (_gate)
        {
            foreach (var other in _db.ListGames())
                if (IsSameOrInside(full, other.GameDataDir) || IsSameOrInside(other.GameDataDir, full))
                    throw VaultError.Argument("folderUsed", $"This folder overlaps the folder of '{other.Name}'.", other.Name);
            return _db.AddGame(name, full, profileName);
        }
    }

    private static bool IsSameOrInside(string path, string parent)
    {
        var p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        var c = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return c.Equals(p, StringComparison.OrdinalIgnoreCase)
            || c.StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public void RemoveGame(string gameId)
    {
        lock (_gate)
        {
            var game = Game(gameId);
            RequireRecovered(game);
            if (_db.GetDeploymentJournal(gameId).Count > 0 || _db.GetVanillaBackups(gameId).Count > 0)
                throw VaultError.Argument("rollbackFirst", "Roll the game back to vanilla before removing it.", game.Name);
            foreach (var mod in _db.ListMods(gameId)) _db.DeleteMod(mod.Id);
            _db.DeleteGame(gameId);
        }
    }

    /// <summary>Runs several calls as one operation that no other change can come between.</summary>
    public void Exclusively(Action action)
    {
        lock (_gate) action();
    }

    /// <summary>Waits for a running change, because that change may still read the stored files.</summary>
    public bool DeleteMod(string modId)
    {
        lock (_gate) return _db.DeleteMod(modId);
    }

    public ModEntry ImportModZip(
        string gameId, string modName, string version, string zipPath, string category = "General",
        string requiresMod = "", string conflictsWith = "", string loadAfter = "", bool stripTopFolder = false)
    {
        _ = Game(gameId);
        _db.RequireFreeModName(gameId, modName);
        var stagingDir = Path.Combine(_vaultRoot, "staging", $"{gameId}_{Guid.NewGuid():N}"[..24]);
        try
        {
            var sha = SafeZipExtractor.ComputeFileSha256(zipPath);
            var files = SafeZipExtractor.ExtractSafeZip(zipPath, stagingDir, maxTotalBytes: MaxModBytes, stripTopFolder: stripTopFolder);
            if (files.Count == 0) throw VaultError.Data("archiveEmpty", "The archive contains no files.");
            return _db.InsertMod(gameId, modName, version, category, requiresMod, conflictsWith, stagingDir, sha, files, loadAfter);
        }
        catch
        {
            TryDeleteDirectory(stagingDir);
            throw;
        }
    }

    public TopologicalSortResult AutoSortLoadOrder(string gameId)
    {
        lock (_gate)
        {
            _ = Game(gameId);
            var all = _db.ListMods(gameId);
            var resolved = DependencyResolver.Resolve(all);
            if (resolved.Succeeded)
            {
                // Disabled mods keep their places; the active ones share the remaining places in the new order.
                var next = new Queue<string>(resolved.OrderedModIds);
                _db.ApplyLoadOrderSequence(all.Select(m => m.Enabled ? next.Dequeue() : m.Id).ToList());
            }
            return resolved;
        }
    }

    /// <summary>Lists, for every file, the active mods that contain it, lowest priority first.</summary>
    private Dictionary<string, List<(ModEntry Mod, ModFileRecord File)>> Claims(string gameId, out List<ModEntry> active)
    {
        active = _db.ListMods(gameId).Where(m => m.Enabled).ToList();
        var claims = new Dictionary<string, List<(ModEntry, ModFileRecord)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in active)
            foreach (var file in _db.GetModFiles(mod.Id))
            {
                if (!claims.TryGetValue(file.RelativePath, out var list)) claims[file.RelativePath] = list = [];
                list.Add((mod, file));
            }
        return claims;
    }

    private static (ModEntry Mod, ModFileRecord File, bool Overridden) Winner(
        string rel, List<(ModEntry Mod, ModFileRecord File)> competitors, Dictionary<string, string> overrides)
    {
        if (overrides.TryGetValue(rel, out var id))
            foreach (var c in competitors)
                if (c.Mod.Id == id) return (c.Mod, c.File, true);
        return (competitors[^1].Mod, competitors[^1].File, false);
    }

    private Dictionary<string, string> Overrides(string gameId)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in _db.ListFileOverrides(gameId)) map[o.RelativePath] = o.WinningModId;
        return map;
    }

    /// <param name="checkDrift">Reads and hashes every deployed file. Leave it out when only the plan is needed.</param>
    public DeploymentPlan BuildPlan(string gameId, bool checkDrift = true)
    {
        var game = Game(gameId);
        var claims = Claims(gameId, out var active);
        var topo = DependencyResolver.Resolve(active);
        var overrides = Overrides(gameId);

        var conflicts = new List<FileConflict>();
        foreach (var (rel, competitors) in claims.Where(c => c.Value.Count > 1).OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            var (mod, _, overridden) = Winner(rel, competitors, overrides);
            conflicts.Add(new FileConflict(rel, mod.Id, mod.Name, overridden,
                competitors.Select(c => new CompetingMod(c.Mod.Id, c.Mod.Name, c.Mod.Version, c.Mod.LoadOrder)).ToList()));
        }

        var journal = _db.GetDeploymentJournal(gameId);
        var toBackUp = 0;
        var drift = new List<string>();
        if (Directory.Exists(game.GameDataDir))
        {
            toBackUp = claims.Keys.Count(rel => !journal.ContainsKey(rel) && File.Exists(Live(game, rel)));
            if (checkDrift)
                foreach (var (rel, (_, sha)) in journal)
                    if (File.Exists(Live(game, rel)) && !SameHash(Live(game, rel), sha)) drift.Add(rel);
        }

        return new DeploymentPlan(gameId, active.Count, claims.Count, toBackUp, conflicts.Count(c => c.IsOverridden),
            topo.HasCycle, topo.CyclePath, drift, conflicts, topo.Warnings);
    }

    public SideBySideDiff CompareConflictingFile(string gameId, string relativePath, string leftModId, string rightModId)
    {
        var game = Game(gameId);
        var norm = relativePath.Replace('\\', '/').TrimStart('/');
        var (leftLabel, leftBytes) = ReadDiffSide(game, norm, leftModId);
        var (rightLabel, rightBytes) = ReadDiffSide(game, norm, rightModId);
        return DiffService.ComputeSideBySide(norm, leftLabel, leftBytes, rightLabel, rightBytes);
    }

    private (string Label, byte[] Bytes) ReadDiffSide(GameEntry game, string norm, string sideId)
    {
        string path, label;
        if (string.Equals(sideId, "vanilla", StringComparison.OrdinalIgnoreCase))
        {
            // Once deployed, the live file belongs to a mod and only the backup is the original.
            var deployed = _db.GetDeploymentJournal(game.Id).ContainsKey(norm);
            path = deployed
                ? _db.GetVanillaBackups(game.Id).TryGetValue(norm, out var bk) ? bk.BackupPath : ""
                : Live(game, norm);
            label = "Vanilla";
        }
        else
        {
            var mod = _db.GetMod(sideId) ?? throw VaultError.ModMissing(sideId);
            if (mod.GameId != game.Id) throw new ArgumentException("Mods do not belong to the requested game.");
            path = SafeZipExtractor.ResolveSafeChildPath(mod.StagingDir, norm);
            label = $"{mod.Name} v{mod.Version}";
        }
        if (!File.Exists(path))
            throw VaultError.With(new FileNotFoundException($"'{norm}' does not exist in {label}."), "diffMissing", label);
        if (new FileInfo(path).Length > DiffService.MaxBytes)
            throw VaultError.Data("diffTooLarge", $"'{norm}' is too large to compare.", norm);
        return (label, File.ReadAllBytes(path));
    }

    public DeployResult Deploy(string gameId, bool preferHardlink = true)
    {
        lock (_gate)
        {
            var game = Game(gameId);
            RequireRecovered(game);
            var claims = Claims(gameId, out var active);
            var topo = DependencyResolver.Resolve(active);
            if (topo.HasCycle)
            {
                var text = $"Deployment blocked by dependency cycle: {string.Join(" -> ", topo.CyclePath)}.";
                return new DeployResult(false, "", "None", 0, 0, 0, 0, false, "cycle", text);
            }

            var overrides = Overrides(gameId);
            var target = new Dictionary<string, Wanted>(StringComparer.OrdinalIgnoreCase);
            foreach (var (rel, competitors) in claims)
            {
                var (mod, file, _) = Winner(rel, competitors, overrides);
                target[rel] = new Wanted(mod.Id, SafeZipExtractor.ResolveSafeChildPath(mod.StagingDir, rel), file.Sha256, file.FileSize);
            }

            // Nothing in the game folder is touched until every stored file has been checked.
            foreach (var (rel, wanted) in target)
                if (!File.Exists(wanted.Source) || !SameHash(wanted.Source, wanted.Sha256))
                    throw VaultError.Data("storedDamaged",
                        $"The stored copy of '{rel}' is missing or damaged. Remove the mod and import its archive again.", rel);

            var r = Apply(game, "Deploy", target, preferHardlink);
            return new DeployResult(r.Error is null, r.TxId, r.Method, r.Error is null ? target.Count : 0, r.BackedUp, r.Removed + r.Restored,
                r.Kept, r.Error is not null, r.Code, r.Error ?? $"Deployed {target.Count} file(s); backed up {r.BackedUp} original(s).");
        }
    }

    public RollbackResult RollbackToVanilla(string gameId)
    {
        lock (_gate)
        {
            var game = Game(gameId);
            RequireRecovered(game);
            var r = Apply(game, "Rollback", new(StringComparer.OrdinalIgnoreCase), preferHardlink: false);
            return new RollbackResult(r.Error is null, r.Removed, r.Restored, r.Kept, r.Code,
                r.Error ?? $"Removed {r.Removed} mod file(s) and restored {r.Restored} original file(s).");
        }
    }

    private sealed record Wanted(string ModId, string Source, string Sha256, long Size);
    private sealed record Outcome(string TxId, string Method, int BackedUp, int Removed, int Restored, int Kept, string Code, string? Error);

    /// <summary>Changes the game folder so that exactly <paramref name="target"/> is deployed on top of the original files.</summary>
    private Outcome Apply(GameEntry game, string kind, Dictionary<string, Wanted> target, bool preferHardlink)
    {
        if (!Directory.Exists(game.GameDataDir))
            throw VaultError.With(new DirectoryNotFoundException($"The game folder does not exist: {game.GameDataDir}"), "folderMissing", game.GameDataDir);

        var txId = $"tx-{Guid.NewGuid():N}"[..15];
        var started = DateTime.UtcNow.ToString("O");
        var journal = _db.GetDeploymentJournal(game.Id);
        var backups = _db.GetVanillaBackups(game.Id);
        var backupDir = Path.Combine(_vaultRoot, "vanilla_backups", game.Id, txId);
        var keptDir = Path.Combine(_vaultRoot, "displaced", game.Id, txId);
        var undoDir = Path.Combine(_vaultRoot, "tx_undo", txId);

        var steps = new List<(TxStep Step, string? Source, long Size)>();
        var newBackups = new Dictionary<string, (string BackupPath, string Sha256)>(StringComparer.OrdinalIgnoreCase);
        int backedUp = 0, removed = 0, restored = 0, kept = 0, links = 0, copies = 0;
        var recorded = false;

        try
        {
            // 1. Copy everything that is about to change. The game folder is only read here.
            foreach (var (rel, wanted) in target.OrderBy(t => t.Key, StringComparer.OrdinalIgnoreCase))
            {
                var live = Live(game, rel);
                var exists = File.Exists(live);
                if (journal.TryGetValue(rel, out var mine))
                {
                    if (backups.TryGetValue(rel, out var known)) newBackups[rel] = known;
                    AddStep(rel, live, exists, mine.Sha256, wanted.Source, wanted.Sha256, wanted.Size);
                }
                else if (exists)
                {
                    var copy = SafeZipExtractor.ResolveSafeChildPath(backupDir, rel);
                    newBackups[rel] = (copy, CopyVerified(live, copy));
                    backedUp++;
                    steps.Add((new TxStep(rel, copy, wanted.Sha256), wanted.Source, wanted.Size));
                }
                else
                {
                    // 1.0 kept records after a rollback; the original may since have disappeared from the game.
                    if (backups.TryGetValue(rel, out var old)) newBackups[rel] = old;
                    steps.Add((new TxStep(rel, null, wanted.Sha256), wanted.Source, wanted.Size));
                }
            }

            foreach (var (rel, (_, sha)) in journal.Where(j => !target.ContainsKey(j.Key)))
            {
                var live = Live(game, rel);
                var exists = File.Exists(live);
                if (backups.TryGetValue(rel, out var original))
                {
                    if (exists && SameHash(live, original.Sha256)) continue; // the original is already back
                    RequireBackup(rel, original);
                    AddStep(rel, live, exists, sha, original.BackupPath, original.Sha256, 0);
                    restored++;
                }
                else if (exists)
                {
                    AddStep(rel, live, exists, sha, null, "", 0);
                    removed++;
                }
            }

            foreach (var (rel, original) in backups.Where(b => !journal.ContainsKey(b.Key) && !target.ContainsKey(b.Key)))
            {
                if (kind != "Rollback") { newBackups[rel] = original; continue; }
                if (File.Exists(Live(game, rel))) continue; // the game's own file is newer than this old record
                RequireBackup(rel, original);
                steps.Add((new TxStep(rel, null, original.Sha256), original.BackupPath, 0));
                restored++;
            }

            // 2. From here on a crash can be undone from the database.
            _db.BeginTransactionLog(new DeployTransactionRecord(txId, game.Id, kind, "InProgress", started, "", 0, 0, 0, ""), steps.Select(s => s.Step).ToList());
            recorded = true;

            // 3. Change the game folder.
            foreach (var (step, source, size) in steps)
            {
                BeforeStep?.Invoke(step.RelativePath);
                var live = Live(game, step.RelativePath);
                if (source is null) NativeFileLinker.DeleteFile(live);
                else if (NativeFileLinker.DeployFileAtomic(source, live, preferHardlink && NativeFileLinker.IsSafeToLink(step.RelativePath, size)) == "Hardlink") links++;
                else copies++;
            }

            // 4. The new file list, the backups and the finished operation become valid together.
            _db.CommitTransactionLog(
                new DeployTransactionRecord(txId, game.Id, kind, "Committed", started, DateTime.UtcNow.ToString("O"), target.Count, backedUp, removed + restored, ""),
                target.Select(t => (t.Key, t.Value.ModId, t.Value.Sha256)).ToList(), newBackups);
        }
        catch (Exception ex) when (ex is not SimulatedCrash)
        {
            var failures = recorded ? Undo(game, txId, steps.Select(s => s.Step).ToList()) : [];
            var record = new DeployTransactionRecord(txId, game.Id, kind, failures.Count == 0 ? "RolledBack" : "InProgress", started,
                failures.Count == 0 ? DateTime.UtcNow.ToString("O") : "", 0, 0, 0, ex.Message);
            if (failures.Count == 0)
            {
                _db.UpsertTransaction(record);
                foreach (var dir in new[] { undoDir, backupDir, keptDir }) TryDeleteDirectory(dir);
                return new Outcome(txId, "None", 0, 0, 0, 0, ex.Data["code"] as string ?? "undone", $"Nothing was changed: {ex.Message}");
            }
            _db.UpsertTransaction(record);
            return new Outcome(txId, "None", 0, 0, 0, 0, "undoIncomplete",
                $"{ex.Message} {failures.Count} file(s) could not be put back yet ({failures[0]}). Close the game and try again.");
        }

        TryDeleteDirectory(undoDir);
        foreach (var (rel, old) in backups)
            if (!newBackups.TryGetValue(rel, out var current) || current.BackupPath != old.BackupPath)
                TryDeleteFile(old.BackupPath);
        var method = links > 0 && copies > 0 ? "Mixed" : links > 0 ? "Hardlink" : copies > 0 ? "Copy" : "None";
        return new Outcome(txId, method, backedUp, removed, restored, kept, "", null);

        // Adds a change to a file that ModVault deployed earlier. If someone edited it since, that version is kept.
        void AddStep(string rel, string live, bool exists, string deployedSha, string? source, string newSha, long size)
        {
            if (!exists) { steps.Add((new TxStep(rel, null, newSha), source, size)); return; }
            var liveSha = SafeZipExtractor.ComputeFileSha256(live);
            if (liveSha == newSha) return;
            var edited = !string.Equals(liveSha, deployedSha, StringComparison.OrdinalIgnoreCase);
            var copy = SafeZipExtractor.ResolveSafeChildPath(edited ? keptDir : undoDir, rel);
            CopyVerified(live, copy);
            if (edited) kept++;
            steps.Add((new TxStep(rel, copy, newSha), source, size));
        }
    }

    private static void RequireBackup(string rel, (string BackupPath, string Sha256) backup)
    {
        if (!File.Exists(backup.BackupPath) || !SameHash(backup.BackupPath, backup.Sha256))
            throw VaultError.Data("backupDamaged",
                $"The backup of '{rel}' is missing or damaged. Let the game launcher repair the game files, then try again.", rel);
    }

    /// <summary>Returns the files that could not be put back; an empty list means the folder is as it was.</summary>
    private List<string> Undo(GameEntry game, string txId, IReadOnlyList<TxStep> steps)
    {
        var failures = new List<string>();
        foreach (var step in steps.Reverse())
        {
            try
            {
                var live = Live(game, step.RelativePath);
                if (step.UndoPath is null)
                {
                    if (!File.Exists(live)) continue;
                    if (!SameHash(live, step.NewSha256))
                        CopyVerified(live, SafeZipExtractor.ResolveSafeChildPath(Path.Combine(_vaultRoot, "displaced", game.Id, txId + "-recovered"), step.RelativePath));
                    NativeFileLinker.DeleteFile(live);
                }
                else if (!File.Exists(live) || !SameHash(live, SafeZipExtractor.ComputeFileSha256(step.UndoPath)))
                {
                    NativeFileLinker.DeployFileAtomic(step.UndoPath, live, preferHardlink: false);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add(step.RelativePath);
            }
        }
        return failures;
    }

    /// <summary>Undoes operations that a crash or a locked file left unfinished.</summary>
    private List<string> Recover(GameEntry game)
    {
        var failures = new List<string>();
        foreach (var tx in _db.ListUnfinishedTransactions(game.Id))
        {
            if (!Directory.Exists(game.GameDataDir)) { failures.Add(game.GameDataDir); continue; }
            var steps = _db.GetTransactionSteps(tx.Id);
            var failed = Undo(game, tx.Id, steps);
            failures.AddRange(failed);
            if (failed.Count > 0) continue;
            _db.UpsertTransaction(tx with
            {
                Status = "RolledBack",
                FinishedUtc = DateTime.UtcNow.ToString("O"),
                Summary = tx.Summary.Length > 0 ? tx.Summary : "ModVault was closed during this operation; it was undone."
            });
            foreach (var dir in steps.Select(s => Path.GetDirectoryName(Live(game, s.RelativePath))!).Distinct().Where(Directory.Exists))
                foreach (var leftover in Directory.GetFiles(dir, NativeFileLinker.TempPrefix + "*.tmp")) TryDeleteFile(leftover);
            foreach (var part in new[] { Path.Combine("tx_undo", tx.Id), Path.Combine("vanilla_backups", game.Id, tx.Id), Path.Combine("displaced", game.Id, tx.Id) })
                TryDeleteDirectory(Path.Combine(_vaultRoot, part));
        }
        return failures;
    }

    private void RequireRecovered(GameEntry game)
    {
        var failures = Recover(game);
        if (failures.Count > 0)
            throw VaultError.With(new IOException($"An earlier operation is not undone yet: '{failures[0]}' is in use or unreachable. Close the game and try again."), "undoIncomplete", failures[0]);
    }

    public IntegrityAuditReport AuditIntegrity(string gameId)
    {
        lock (_gate)
        {
            var game = Game(gameId);
            var issues = new List<string>();
            int staged = 0, deployed = 0, vanilla = 0;

            foreach (var mod in _db.ListMods(gameId))
                foreach (var file in _db.GetModFiles(mod.Id))
                {
                    staged++;
                    Check(SafeZipExtractor.ResolveSafeChildPath(mod.StagingDir, file.RelativePath), file.Sha256, "Staged missing", "Staged SHA-256 mismatch", $"{mod.Name}/{file.RelativePath}");
                }
            foreach (var (rel, (_, sha)) in _db.GetDeploymentJournal(gameId))
            {
                deployed++;
                Check(Live(game, rel), sha, "Deployed missing in game dir", "Deployed external drift", rel);
            }
            foreach (var (rel, (path, sha)) in _db.GetVanillaBackups(gameId))
            {
                vanilla++;
                Check(path, sha, "Vanilla backup missing", "Vanilla backup SHA-256 mismatch", rel);
            }
            return new IntegrityAuditReport(gameId, DateTime.UtcNow.ToString("O"), staged, deployed, vanilla, issues, issues.Count == 0);

            void Check(string path, string sha, string missing, string changed, string label)
            {
                if (!File.Exists(path)) issues.Add($"{missing}: {label}");
                else if (!SameHash(path, sha)) issues.Add($"{changed}: {label}");
            }
        }
    }

    private GameEntry Game(string gameId) => _db.GetGame(gameId) ?? throw VaultError.GameMissing(gameId);

    private static string Live(GameEntry game, string rel) => SafeZipExtractor.ResolveSafeChildPath(game.GameDataDir, rel);

    private static bool SameHash(string path, string sha) =>
        string.Equals(SafeZipExtractor.ComputeFileSha256(path), sha, StringComparison.OrdinalIgnoreCase);

    private static string CopyVerified(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(from, to, overwrite: true);
        File.SetAttributes(to, FileAttributes.Normal);
        var sha = SafeZipExtractor.ComputeFileSha256(to);
        return SameHash(from, sha) ? sha : throw new IOException($"'{from}' changed while it was being copied.");
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDeleteFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
