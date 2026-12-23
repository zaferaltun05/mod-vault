using Microsoft.Data.Sqlite;

namespace ModVault.Core;

public sealed class ModVaultDatabase : IDisposable
{
    private readonly SqliteConnection _conn;

    public ModVaultDatabase(string dbPath)
    {
        var full = Path.GetFullPath(dbPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        _conn = new SqliteConnection($"Data Source={full};Pooling=False");
        _conn.Open();

        using var pragma = _conn.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode = WAL; PRAGMA foreign_keys = ON;";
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
            """;
        cmd.ExecuteNonQuery();
    }

    public GameEntry AddGame(string name, string gameDataDir, string profileName = "Default")
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Game name is required.");
        if (string.IsNullOrWhiteSpace(gameDataDir)) throw new ArgumentException("Game data dir is required.");
        var entry = new GameEntry(
            $"game-{Guid.NewGuid():N}"[..13],
            name.Trim(),
            Path.GetFullPath(gameDataDir.Trim()),
            string.IsNullOrWhiteSpace(profileName) ? "Default" : profileName.Trim(),
            DateTime.UtcNow.ToString("O"));

        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "INSERT INTO games (id, name, game_data_dir, profile_name, created_utc) VALUES ($id, $n, $dir, $p, $c);";
        cmd.Parameters.AddWithValue("$id", entry.Id);
        cmd.Parameters.AddWithValue("$n", entry.Name);
        cmd.Parameters.AddWithValue("$dir", entry.GameDataDir);
        cmd.Parameters.AddWithValue("$p", entry.ProfileName);
        cmd.Parameters.AddWithValue("$c", entry.CreatedUtc);
        cmd.ExecuteNonQuery();
        return entry;
    }

    public GameEntry? GetGame(string gameId)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT id, name, game_data_dir, profile_name, created_utc FROM games WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", gameId);
        using var r = cmd.ExecuteReader();
        return r.Read() ? new GameEntry(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4)) : null;
    }

    public IReadOnlyList<GameEntry> ListGames()
    {
        var list = new List<GameEntry>();
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT id, name, game_data_dir, profile_name, created_utc FROM games ORDER BY created_utc ASC;";
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(new GameEntry(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4)));
        return list;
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
        IReadOnlyList<(string RelativePath, long FileSize, string Sha256)> files)
    {
        var nextOrder = ListMods(gameId).Select(m => m.LoadOrder).DefaultIfEmpty(0).Max() + 1;
        var mod = new ModEntry(
            Id: $"mod-{Guid.NewGuid():N}"[..12],
            GameId: gameId,
            Name: name.Trim(),
            Version: string.IsNullOrWhiteSpace(version) ? "1.0.0" : version.Trim(),
            Category: string.IsNullOrWhiteSpace(category) ? "General" : category.Trim(),
            Enabled: true,
            LoadOrder: nextOrder,
            RequiresMod: requiresMod?.Trim() ?? "",
            ConflictsWith: conflictsWith?.Trim() ?? "",
            StagingDir: Path.GetFullPath(stagingDir),
            ArchiveSha256: archiveSha256,
            FileCount: files.Count,
            ImportedUtc: DateTime.UtcNow.ToString("O"));

        using var tx = _conn.BeginTransaction();
        using (var cmd = _conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO mods (id, game_id, name, version, category, enabled, load_order, requires_mod, conflicts_with, staging_dir, archive_sha256, file_count, imported_utc)
                VALUES ($id, $gid, $n, $v, $cat, $en, $lo, $req, $conf, $st, $sha, $fc, $imp);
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
            cmd.Parameters.AddWithValue("$st", mod.StagingDir);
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

    public IReadOnlyList<ModEntry> ListMods(string gameId)
    {
        var list = new List<ModEntry>();
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT id, game_id, name, version, category, enabled, load_order, requires_mod, conflicts_with, staging_dir, archive_sha256, file_count, imported_utc FROM mods WHERE game_id = $gid ORDER BY load_order ASC;";
        cmd.Parameters.AddWithValue("$gid", gameId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new ModEntry(
                r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                r.GetInt32(5) != 0, r.GetInt32(6), r.GetString(7), r.GetString(8),
                r.GetString(9), r.GetString(10), r.GetInt32(11), r.GetString(12)));
        }
        return list;
    }

    public IReadOnlyList<ModFileRecord> GetModFiles(string modId)
    {
        var list = new List<ModFileRecord>();
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT mod_id, relative_path, file_size, sha256 FROM mod_files WHERE mod_id = $mid ORDER BY relative_path ASC;";
        cmd.Parameters.AddWithValue("$mid", modId);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(new ModFileRecord(r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetString(3)));
        return list;
    }

    public bool ToggleMod(string modId)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "UPDATE mods SET enabled = CASE WHEN enabled = 1 THEN 0 ELSE 1 END WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", modId);
        return cmd.ExecuteNonQuery() > 0;
    }

    public bool SetLoadOrder(string modId, int newOrder)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "UPDATE mods SET load_order = $lo WHERE id = $id;";
        cmd.Parameters.AddWithValue("$lo", Math.Max(1, newOrder));
        cmd.Parameters.AddWithValue("$id", modId);
        return cmd.ExecuteNonQuery() > 0;
    }

    public bool DeleteMod(string modId)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "DELETE FROM mods WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", modId);
        return cmd.ExecuteNonQuery() > 0;
    }

    public Dictionary<string, (string BackupPath, string Sha256)> GetVanillaBackups(string gameId)
    {
        var map = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT relative_path, backup_path, original_sha256 FROM vanilla_backups WHERE game_id = $gid;";
        cmd.Parameters.AddWithValue("$gid", gameId);
        using var r = cmd.ExecuteReader();
        while (r.Read()) map[r.GetString(0)] = (r.GetString(1), r.GetString(2));
        return map;
    }

    public void RecordVanillaBackup(string gameId, string relPath, string backupPath, string originalSha256)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO vanilla_backups (game_id, relative_path, backup_path, original_sha256, backed_up_utc)
            VALUES ($gid, $rp, $bp, $sha, $utc);
            """;
        cmd.Parameters.AddWithValue("$gid", gameId);
        cmd.Parameters.AddWithValue("$rp", relPath);
        cmd.Parameters.AddWithValue("$bp", backupPath);
        cmd.Parameters.AddWithValue("$sha", originalSha256);
        cmd.Parameters.AddWithValue("$utc", DateTime.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public Dictionary<string, (string ModId, string Sha256)> GetDeploymentJournal(string gameId)
    {
        var map = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT relative_path, mod_id, deployed_sha256 FROM deployment_journal WHERE game_id = $gid;";
        cmd.Parameters.AddWithValue("$gid", gameId);
        using var r = cmd.ExecuteReader();
        while (r.Read()) map[r.GetString(0)] = (r.GetString(1), r.GetString(2));
        return map;
    }

    public void ReplaceDeploymentJournal(string gameId, IReadOnlyList<(string RelPath, string ModId, string Sha256)> entries)
    {
        using var tx = _conn.BeginTransaction();
        using (var del = _conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM deployment_journal WHERE game_id = $gid;";
            del.Parameters.AddWithValue("$gid", gameId);
            del.ExecuteNonQuery();
        }
        var now = DateTime.UtcNow.ToString("O");
        foreach (var (rp, mid, sha) in entries)
        {
            using var ins = _conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = "INSERT INTO deployment_journal (game_id, relative_path, mod_id, deployed_sha256, deployed_utc) VALUES ($gid, $rp, $mid, $sha, $utc);";
            ins.Parameters.AddWithValue("$gid", gameId);
            ins.Parameters.AddWithValue("$rp", rp);
            ins.Parameters.AddWithValue("$mid", mid);
            ins.Parameters.AddWithValue("$sha", sha);
            ins.Parameters.AddWithValue("$utc", now);
            ins.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void ClearVanillaBackups(string gameId)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "DELETE FROM vanilla_backups WHERE game_id = $gid;";
        cmd.Parameters.AddWithValue("$gid", gameId);
        cmd.ExecuteNonQuery();
    }

    public void Dispose() => _conn.Dispose();
}
