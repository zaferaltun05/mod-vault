using Microsoft.Data.Sqlite;

namespace ModVault.Core;

public sealed class ModVaultDatabase : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly object _sync = new();

    /// <summary>Paths inside the vault are stored relative to this folder, so that the portable folder can be moved.</summary>
    internal string VaultRoot { get; set; }

    public ModVaultDatabase(string dbPath)
    {
        var full = Path.GetFullPath(dbPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        _conn = new SqliteConnection($"Data Source={full};Pooling=False");
        _conn.Open();
        VaultRoot = Path.GetDirectoryName(full)!;

        using var pragma = _conn.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode = WAL; PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        InitSchema();
    }

    private void InitSchema()
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS games (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                game_data_dir TEXT NOT NULL,
                profile_name TEXT NOT NULL DEFAULT 'Default',
                created_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS mods (
                id TEXT PRIMARY KEY,
                game_id TEXT NOT NULL REFERENCES games(id) ON DELETE CASCADE,
                name TEXT NOT NULL,
                version TEXT NOT NULL,
                category TEXT NOT NULL DEFAULT 'General',
                enabled INTEGER NOT NULL DEFAULT 1,
                load_order INTEGER NOT NULL,
                requires_mod TEXT NOT NULL DEFAULT '',
                conflicts_with TEXT NOT NULL DEFAULT '',
                load_after TEXT NOT NULL DEFAULT '',
                staging_dir TEXT NOT NULL,
                archive_sha256 TEXT NOT NULL,
                file_count INTEGER NOT NULL,
                imported_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS mod_files (
                mod_id TEXT NOT NULL REFERENCES mods(id) ON DELETE CASCADE,
                relative_path TEXT NOT NULL,
                file_size INTEGER NOT NULL,
                sha256 TEXT NOT NULL,
                PRIMARY KEY (mod_id, relative_path)
            );

            CREATE TABLE IF NOT EXISTS file_overrides (
                game_id TEXT NOT NULL REFERENCES games(id) ON DELETE CASCADE,
                relative_path TEXT NOT NULL,
                winning_mod_id TEXT NOT NULL REFERENCES mods(id) ON DELETE CASCADE,
                updated_utc TEXT NOT NULL,
                PRIMARY KEY (game_id, relative_path)
            );

            CREATE TABLE IF NOT EXISTS vanilla_backups (
                game_id TEXT NOT NULL REFERENCES games(id) ON DELETE CASCADE,
                relative_path TEXT NOT NULL,
                backup_path TEXT NOT NULL,
                original_sha256 TEXT NOT NULL,
                backed_up_utc TEXT NOT NULL,
                PRIMARY KEY (game_id, relative_path)
            );

            CREATE TABLE IF NOT EXISTS deployment_journal (
                game_id TEXT NOT NULL REFERENCES games(id) ON DELETE CASCADE,
                relative_path TEXT NOT NULL,
                mod_id TEXT NOT NULL,
                deployed_sha256 TEXT NOT NULL,
                deployed_utc TEXT NOT NULL,
                PRIMARY KEY (game_id, relative_path)
            );

            CREATE TABLE IF NOT EXISTS deploy_transactions (
                id TEXT PRIMARY KEY,
                game_id TEXT NOT NULL REFERENCES games(id) ON DELETE CASCADE,
                kind TEXT NOT NULL,
                status TEXT NOT NULL,
                started_utc TEXT NOT NULL,
                finished_utc TEXT NOT NULL,
                files_deployed INTEGER NOT NULL,
                files_backed_up INTEGER NOT NULL,
                files_removed INTEGER NOT NULL,
                summary TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS deploy_steps (
                tx_id TEXT NOT NULL REFERENCES deploy_transactions(id) ON DELETE CASCADE,
                seq INTEGER NOT NULL,
                relative_path TEXT NOT NULL,
                undo_path TEXT,
                new_sha256 TEXT NOT NULL,
                PRIMARY KEY (tx_id, seq)
            );
            """;
        cmd.ExecuteNonQuery();

        // Safe migration for v1.0 databases missing load_after column
        using var check = _conn.CreateCommand();
        check.CommandText = "SELECT COUNT(*) FROM pragma_table_info('mods') WHERE name = 'load_after';";
        if ((long)check.ExecuteScalar()! == 0)
        {
            using var mig = _conn.CreateCommand();
            mig.CommandText = "ALTER TABLE mods ADD COLUMN load_after TEXT NOT NULL DEFAULT '';";
            mig.ExecuteNonQuery();
        }
    }

    private string ToStored(string path)
    {
        var rel = Path.GetRelativePath(VaultRoot, Path.GetFullPath(path));
        return Path.IsPathRooted(rel) || rel.StartsWith("..", StringComparison.Ordinal) ? Path.GetFullPath(path) : rel.Replace('\\', '/');
    }

    private string FromStored(string stored)
    {
        if (!Path.IsPathRooted(stored)) return Path.GetFullPath(Path.Combine(VaultRoot, stored));
        // 1.0 stored full paths. If the folder was moved or copied since, the same file is under the new vault folder.
        string? here = null;
        var unified = stored.Replace('\\', '/');
        foreach (var part in new[] { "/staging/", "/vanilla_backups/" })
            if (unified.LastIndexOf(part, StringComparison.OrdinalIgnoreCase) is >= 0 and var at)
                here ??= Path.GetFullPath(Path.Combine(VaultRoot, unified[(at + 1)..]));
        if (here is null || Directory.Exists(here) || File.Exists(here)) return here ?? stored;
        return Directory.Exists(stored) || File.Exists(stored) ? stored : here;
    }

    public GameEntry AddGame(string name, string gameDataDir, string profileName = "Default")
    {
        if (string.IsNullOrWhiteSpace(name)) throw VaultError.Argument("nameMissing", "Game name is required.");
        if (string.IsNullOrWhiteSpace(gameDataDir)) throw new ArgumentException("Game data dir is required.");
        var entry = new GameEntry(
            $"game-{Guid.NewGuid():N}"[..13],
            name.Trim(),
            Path.GetFullPath(gameDataDir.Trim()),
            string.IsNullOrWhiteSpace(profileName) ? "Default" : profileName.Trim(),
            DateTime.UtcNow.ToString("O"));

        lock (_sync)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "INSERT INTO games (id, name, game_data_dir, profile_name, created_utc) VALUES ($id, $n, $dir, $p, $c);";
            cmd.Parameters.AddWithValue("$id", entry.Id);
            cmd.Parameters.AddWithValue("$n", entry.Name);
            cmd.Parameters.AddWithValue("$dir", entry.GameDataDir);
            cmd.Parameters.AddWithValue("$p", entry.ProfileName);
            cmd.Parameters.AddWithValue("$c", entry.CreatedUtc);
            cmd.ExecuteNonQuery();
        }
        return entry;
    }

    public GameEntry? GetGame(string gameId)
    {
        lock (_sync)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT id, name, game_data_dir, profile_name, created_utc FROM games WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", gameId);
            using var r = cmd.ExecuteReader();
            return r.Read() ? new GameEntry(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4)) : null;
        }
    }

    public IReadOnlyList<GameEntry> ListGames()
    {
        lock (_sync)
        {
            var list = new List<GameEntry>();
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT id, name, game_data_dir, profile_name, created_utc FROM games ORDER BY created_utc ASC;";
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(new GameEntry(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4)));
            return list;
        }
    }

    public ModEntry InsertMod(
        string gameId,
        string name,
        string version,
        string category,
        string requiresMod,
        string conflictsWith,
        string stagingDir,
        string archiveSha256,
        IReadOnlyList<(string RelativePath, long FileSize, string Sha256)> files,
        string loadAfter = "")
    {
        lock (_sync)
        {
            var nextOrder = ListModsInternal(gameId).Select(m => m.LoadOrder).DefaultIfEmpty(0).Max() + 1;
            var mod = new ModEntry(
                Id: $"mod-{Guid.NewGuid():N}"[..12],
                GameId: gameId,
                Name: name.Trim(),
                Version: string.IsNullOrWhiteSpace(version) ? "1.0.0" : version.Trim(),
                Category: string.IsNullOrWhiteSpace(category) ? "General" : category.Trim(),
                Enabled: true,
                LoadOrder: nextOrder,
                RequiresMod: DependencyResolver.CheckedRule(requiresMod),
                ConflictsWith: DependencyResolver.CheckedRule(conflictsWith),
                LoadAfter: DependencyResolver.CheckedRule(loadAfter),
                StagingDir: Path.GetFullPath(stagingDir),
                ArchiveSha256: archiveSha256,
                FileCount: files.Count,
                ImportedUtc: DateTime.UtcNow.ToString("O"));

            RequireFreeModName(gameId, name);
            using var tx = _conn.BeginTransaction();
            using (var cmd = _conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO mods (id, game_id, name, version, category, enabled, load_order, requires_mod, conflicts_with, load_after, staging_dir, archive_sha256, file_count, imported_utc)
                    VALUES ($id, $gid, $n, $v, $cat, $en, $lo, $req, $conf, $la, $st, $sha, $fc, $imp);
                    """;
                cmd.Parameters.AddWithValue("$id", mod.Id);
                cmd.Parameters.AddWithValue("$gid", mod.GameId);
                cmd.Parameters.AddWithValue("$n", mod.Name);
                cmd.Parameters.AddWithValue("$v", mod.Version);
                cmd.Parameters.AddWithValue("$cat", mod.Category);
                cmd.Parameters.AddWithValue("$en", 1);
                cmd.Parameters.AddWithValue("$lo", mod.LoadOrder);
                cmd.Parameters.AddWithValue("$req", mod.RequiresMod);
                cmd.Parameters.AddWithValue("$conf", mod.ConflictsWith);
                cmd.Parameters.AddWithValue("$la", mod.LoadAfter);
                cmd.Parameters.AddWithValue("$st", ToStored(mod.StagingDir));
                cmd.Parameters.AddWithValue("$sha", mod.ArchiveSha256);
                cmd.Parameters.AddWithValue("$fc", mod.FileCount);
                cmd.Parameters.AddWithValue("$imp", mod.ImportedUtc);
                cmd.ExecuteNonQuery();
            }
            foreach (var (rp, sz, sha) in files)
            {
                using var fcmd = _conn.CreateCommand();
                fcmd.Transaction = tx;
                fcmd.CommandText = "INSERT INTO mod_files (mod_id, relative_path, file_size, sha256) VALUES ($mid, $rp, $sz, $sha);";
                fcmd.Parameters.AddWithValue("$mid", mod.Id);
                fcmd.Parameters.AddWithValue("$rp", rp);
                fcmd.Parameters.AddWithValue("$sz", sz);
                fcmd.Parameters.AddWithValue("$sha", sha);
                fcmd.ExecuteNonQuery();
            }
            tx.Commit();
            return mod;
        }
    }

    /// <summary>Rules refer to mods by name, so a name may exist only once per game.</summary>
    public void RequireFreeModName(string gameId, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw VaultError.Argument("nameMissing", "Mod name is required.");
        if (name.IndexOfAny(['<', '>', '=', '^', '~', '@', ';', ',']) >= 0)
            throw VaultError.Argument("nameInvalid", "A mod name cannot contain < > = ^ ~ @ ; or a comma.", name.Trim());
        if (ListMods(gameId).Any(m => string.Equals(m.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)))
            throw VaultError.Argument("nameUsed", $"This game already has a mod named '{name.Trim()}'.", name.Trim());
    }

    public IReadOnlyList<ModEntry> ListMods(string gameId)
    {
        lock (_sync) return ListModsInternal(gameId);
    }

    private List<ModEntry> ListModsInternal(string gameId)
    {
        var list = new List<ModEntry>();
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT id, game_id, name, version, category, enabled, load_order, requires_mod, conflicts_with, load_after, staging_dir, archive_sha256, file_count, imported_utc FROM mods WHERE game_id = $gid ORDER BY load_order ASC, name ASC;";
        cmd.Parameters.AddWithValue("$gid", gameId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new ModEntry(
                r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                r.GetInt32(5) != 0, r.GetInt32(6), r.GetString(7), r.GetString(8), r.GetString(9),
                FromStored(r.GetString(10)), r.GetString(11), r.GetInt32(12), r.GetString(13)));
        }
        return list;
    }

    public ModEntry? GetMod(string modId)
    {
        lock (_sync)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT id, game_id, name, version, category, enabled, load_order, requires_mod, conflicts_with, load_after, staging_dir, archive_sha256, file_count, imported_utc FROM mods WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", modId);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            return new ModEntry(
                r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                r.GetInt32(5) != 0, r.GetInt32(6), r.GetString(7), r.GetString(8), r.GetString(9),
                FromStored(r.GetString(10)), r.GetString(11), r.GetInt32(12), r.GetString(13));
        }
    }

    public IReadOnlyList<ModFileRecord> GetModFiles(string modId)
    {
        lock (_sync)
        {
            var list = new List<ModFileRecord>();
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT mod_id, relative_path, file_size, sha256 FROM mod_files WHERE mod_id = $mid ORDER BY relative_path ASC;";
            cmd.Parameters.AddWithValue("$mid", modId);
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(new ModFileRecord(r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetString(3)));
            return list;
        }
    }

    public bool ToggleMod(string modId)
    {
        lock (_sync)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE mods SET enabled = CASE WHEN enabled = 1 THEN 0 ELSE 1 END WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", modId);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    /// <summary>Moves a mod to a position (1 is loaded first) and renumbers the others, so positions stay unique.</summary>
    public bool SetLoadOrder(string modId, int position)
    {
        lock (_sync)
        {
            if (GetMod(modId) is not { } mod) return false;
            var ids = ListModsInternal(mod.GameId).Select(m => m.Id).ToList();
            ids.Remove(modId);
            ids.Insert(Math.Clamp(position, 1, ids.Count + 1) - 1, modId);
            ApplyLoadOrderSequence(ids);
            return true;
        }
    }

    public void ApplyLoadOrderSequence(IReadOnlyList<string> orderedModIds)
    {
        lock (_sync)
        {
            using var tx = _conn.BeginTransaction();
            for (int i = 0; i < orderedModIds.Count; i++)
            {
                using var cmd = _conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE mods SET load_order = $lo WHERE id = $id;";
                cmd.Parameters.AddWithValue("$lo", i + 1);
                cmd.Parameters.AddWithValue("$id", orderedModIds[i]);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public bool UpdateModRules(string modId, string requiresMod, string conflictsWith, string loadAfter)
    {
        lock (_sync)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE mods SET requires_mod = $req, conflicts_with = $conf, load_after = $la WHERE id = $id;";
            cmd.Parameters.AddWithValue("$req", DependencyResolver.CheckedRule(requiresMod));
            cmd.Parameters.AddWithValue("$conf", DependencyResolver.CheckedRule(conflictsWith));
            cmd.Parameters.AddWithValue("$la", DependencyResolver.CheckedRule(loadAfter));
            cmd.Parameters.AddWithValue("$id", modId);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    /// <summary>Applies an imported profile completely or not at all. Mods that are not in the profile go last.</summary>
    public void ApplyProfile(
        string gameId,
        IReadOnlyList<(string ModId, bool Enabled, string Requires, string Conflicts, string After)> mods,
        IReadOnlyList<(string RelativePath, string ModId)> overrides)
    {
        lock (_sync)
        {
            var order = mods.Select(m => m.ModId).ToList();
            order.AddRange(ListModsInternal(gameId).Select(m => m.Id).Where(id => !order.Contains(id)));
            using var tx = _conn.BeginTransaction();
            foreach (var m in mods)
                Execute(tx, "UPDATE mods SET enabled = $en, requires_mod = $req, conflicts_with = $conf, load_after = $la WHERE id = $id;",
                    ("$en", m.Enabled ? 1 : 0), ("$req", DependencyResolver.CheckedRule(m.Requires)), ("$conf", DependencyResolver.CheckedRule(m.Conflicts)), ("$la", DependencyResolver.CheckedRule(m.After)), ("$id", m.ModId));
            for (var i = 0; i < order.Count; i++)
                Execute(tx, "UPDATE mods SET load_order = $lo WHERE id = $id;", ("$lo", i + 1), ("$id", order[i]));
            Execute(tx, "DELETE FROM file_overrides WHERE game_id = $gid;", ("$gid", gameId));
            foreach (var (rel, id) in overrides)
                Execute(tx, "INSERT OR REPLACE INTO file_overrides (game_id, relative_path, winning_mod_id, updated_utc) VALUES ($gid, $rp, $mid, $utc);",
                    ("$gid", gameId), ("$rp", rel), ("$mid", id), ("$utc", DateTime.UtcNow.ToString("O")));
            tx.Commit();
        }
    }

    private void Execute(SqliteTransaction? tx, string sql, params (string Name, object? Value)[] values)
    {
        using var cmd = _conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in values) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public bool DeleteMod(string modId)
    {
        lock (_sync)
        {
            if (GetMod(modId) is not { } mod) return false;
            Execute(null, "DELETE FROM mods WHERE id = $id;", ("$id", modId));
            var staging = Path.Combine(VaultRoot, "staging") + Path.DirectorySeparatorChar;
            if (mod.StagingDir.StartsWith(staging, StringComparison.OrdinalIgnoreCase) && Directory.Exists(mod.StagingDir))
            {
                try { Directory.Delete(mod.StagingDir, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            return true;
        }
    }

    internal void DeleteGame(string gameId)
    {
        lock (_sync) Execute(null, "DELETE FROM games WHERE id = $id;", ("$id", gameId));
    }

    public void SetFileOverride(string gameId, string relativePath, string winningModId)
    {
        var norm = relativePath.Replace('\\', '/').TrimStart('/');
        lock (_sync)
        {
            // Stored exactly as the mod spells it, so one file cannot get two choices that differ only in case.
            var known = GetMod(winningModId)?.GameId == gameId
                ? GetModFiles(winningModId).FirstOrDefault(f => string.Equals(f.RelativePath, norm, StringComparison.OrdinalIgnoreCase))?.RelativePath
                : null;
            if (known is null)
                throw VaultError.Argument("overrideInvalid", $"The chosen mod does not contain '{norm}'.", norm);
            Execute(null, "DELETE FROM file_overrides WHERE game_id = $gid AND relative_path = $rp COLLATE NOCASE;", ("$gid", gameId), ("$rp", known));
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO file_overrides (game_id, relative_path, winning_mod_id, updated_utc)
                VALUES ($gid, $rp, $mid, $utc)
                ON CONFLICT(game_id, relative_path) DO UPDATE SET winning_mod_id = excluded.winning_mod_id, updated_utc = excluded.updated_utc;
                """;
            cmd.Parameters.AddWithValue("$gid", gameId);
            cmd.Parameters.AddWithValue("$rp", known);
            cmd.Parameters.AddWithValue("$mid", winningModId);
            cmd.Parameters.AddWithValue("$utc", DateTime.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public bool ClearFileOverride(string gameId, string relativePath)
    {
        var norm = relativePath.Replace('\\', '/').TrimStart('/');
        lock (_sync)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM file_overrides WHERE game_id = $gid AND relative_path = $rp COLLATE NOCASE;";
            cmd.Parameters.AddWithValue("$gid", gameId);
            cmd.Parameters.AddWithValue("$rp", norm);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public IReadOnlyList<FileOverride> ListFileOverrides(string gameId)
    {
        lock (_sync)
        {
            var list = new List<FileOverride>();
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT game_id, relative_path, winning_mod_id, updated_utc FROM file_overrides WHERE game_id = $gid ORDER BY relative_path ASC;";
            cmd.Parameters.AddWithValue("$gid", gameId);
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(new FileOverride(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)));
            return list;
        }
    }

    public Dictionary<string, (string BackupPath, string Sha256)> GetVanillaBackups(string gameId)
    {
        lock (_sync)
        {
            var map = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT relative_path, backup_path, original_sha256 FROM vanilla_backups WHERE game_id = $gid;";
            cmd.Parameters.AddWithValue("$gid", gameId);
            using var r = cmd.ExecuteReader();
            while (r.Read()) map[r.GetString(0)] = (FromStored(r.GetString(1)), r.GetString(2));
            return map;
        }
    }

    public Dictionary<string, (string ModId, string Sha256)> GetDeploymentJournal(string gameId)
    {
        lock (_sync)
        {
            var map = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT relative_path, mod_id, deployed_sha256 FROM deployment_journal WHERE game_id = $gid;";
            cmd.Parameters.AddWithValue("$gid", gameId);
            using var r = cmd.ExecuteReader();
            while (r.Read()) map[r.GetString(0)] = (r.GetString(1), r.GetString(2));
            return map;
        }
    }

    private const string TxColumns = "id, game_id, kind, status, started_utc, finished_utc, files_deployed, files_backed_up, files_removed, summary";

    internal void UpsertTransaction(DeployTransactionRecord rec)
    {
        lock (_sync) UpsertTransaction(null, rec);
    }

    private void UpsertTransaction(SqliteTransaction? tx, DeployTransactionRecord rec) => Execute(tx, $"""
        INSERT INTO deploy_transactions ({TxColumns}) VALUES ($id, $gid, $k, $st, $s, $f, $fd, $fb, $fr, $sum)
        ON CONFLICT(id) DO UPDATE SET status = excluded.status, finished_utc = excluded.finished_utc, files_deployed = excluded.files_deployed,
            files_backed_up = excluded.files_backed_up, files_removed = excluded.files_removed, summary = excluded.summary;
        """,
        ("$id", rec.Id), ("$gid", rec.GameId), ("$k", rec.Kind), ("$st", rec.Status), ("$s", rec.StartedUtc), ("$f", rec.FinishedUtc),
        ("$fd", rec.FilesDeployed), ("$fb", rec.FilesBackedUp), ("$fr", rec.FilesRemoved), ("$sum", rec.Summary));

    /// <summary>Writes down how to undo every step. This must be stored before the first file changes.</summary>
    internal void BeginTransactionLog(DeployTransactionRecord rec, IReadOnlyList<TxStep> steps)
    {
        lock (_sync)
        {
            using var tx = _conn.BeginTransaction();
            UpsertTransaction(tx, rec);
            for (var i = 0; i < steps.Count; i++)
                Execute(tx, "INSERT INTO deploy_steps (tx_id, seq, relative_path, undo_path, new_sha256) VALUES ($t, $i, $rp, $u, $sha);",
                    ("$t", rec.Id), ("$i", i), ("$rp", steps[i].RelativePath), ("$u", steps[i].UndoPath is { } u ? ToStored(u) : null), ("$sha", steps[i].NewSha256));
            tx.Commit();
        }
    }

    internal void CommitTransactionLog(
        DeployTransactionRecord rec,
        IReadOnlyList<(string RelPath, string ModId, string Sha256)> journal,
        IReadOnlyDictionary<string, (string BackupPath, string Sha256)> backups)
    {
        lock (_sync)
        {
            using var tx = _conn.BeginTransaction();
            Execute(tx, "DELETE FROM deployment_journal WHERE game_id = $gid;", ("$gid", rec.GameId));
            Execute(tx, "DELETE FROM vanilla_backups WHERE game_id = $gid;", ("$gid", rec.GameId));
            foreach (var (rel, mod, sha) in journal)
                Execute(tx, "INSERT INTO deployment_journal (game_id, relative_path, mod_id, deployed_sha256, deployed_utc) VALUES ($gid, $rp, $mid, $sha, $utc);",
                    ("$gid", rec.GameId), ("$rp", rel), ("$mid", mod), ("$sha", sha), ("$utc", rec.FinishedUtc));
            foreach (var (rel, (path, sha)) in backups)
                Execute(tx, "INSERT INTO vanilla_backups (game_id, relative_path, backup_path, original_sha256, backed_up_utc) VALUES ($gid, $rp, $bp, $sha, $utc);",
                    ("$gid", rec.GameId), ("$rp", rel), ("$bp", ToStored(path)), ("$sha", sha), ("$utc", rec.FinishedUtc));
            Execute(tx, "DELETE FROM deploy_steps WHERE tx_id = $t;", ("$t", rec.Id));
            UpsertTransaction(tx, rec);
            tx.Commit();
        }
    }

    internal IReadOnlyList<TxStep> GetTransactionSteps(string txId)
    {
        lock (_sync)
        {
            var list = new List<TxStep>();
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT relative_path, undo_path, new_sha256 FROM deploy_steps WHERE tx_id = $t ORDER BY seq;";
            cmd.Parameters.AddWithValue("$t", txId);
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(new TxStep(r.GetString(0), r.IsDBNull(1) ? null : FromStored(r.GetString(1)), r.GetString(2)));
            return list;
        }
    }

    public IReadOnlyList<DeployTransactionRecord> ListTransactions(string gameId) =>
        QueryTransactions("WHERE game_id = $gid ORDER BY started_utc DESC LIMIT 25", gameId);

    internal IReadOnlyList<DeployTransactionRecord> ListUnfinishedTransactions(string gameId) =>
        QueryTransactions("WHERE game_id = $gid AND status = 'InProgress' ORDER BY started_utc DESC", gameId);

    private List<DeployTransactionRecord> QueryTransactions(string filter, string gameId)
    {
        lock (_sync)
        {
            var list = new List<DeployTransactionRecord>();
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = $"SELECT {TxColumns} FROM deploy_transactions {filter};";
            cmd.Parameters.AddWithValue("$gid", gameId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(new DeployTransactionRecord(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
                    r.GetInt32(6), r.GetInt32(7), r.GetInt32(8), r.GetString(9)));
            return list;
        }
    }

    public void Dispose() => _conn.Dispose();
}
