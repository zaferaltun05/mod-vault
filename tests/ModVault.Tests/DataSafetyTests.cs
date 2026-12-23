using System.IO.Compression;
using ModVault.Core;
using Xunit;

namespace ModVault.Tests;

/// <summary>Every test here failed on the first 1.1.0 draft. They guard against losing game, user or mod files.</summary>
public sealed class DataSafetyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"mv-safe-{Guid.NewGuid():N}");
    private readonly string _gameDir;
    private readonly ModVaultDatabase _db;
    private readonly DeploymentEngine _engine;
    private readonly GameEntry _game;

    public DataSafetyTests()
    {
        _gameDir = Path.Combine(_root, "game", "Data");
        Directory.CreateDirectory(_gameDir);
        File.WriteAllText(Live("hud.xml"), "VANILLA");
        _db = new ModVaultDatabase(Path.Combine(_root, "mv.db"));
        _engine = new DeploymentEngine(_db, Path.Combine(_root, "vault"));
        _game = _db.AddGame("Test", _gameDir);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private string Live(string rel) => Path.Combine(_gameDir, rel);

    private ModEntry Import(string name, params (string Path, string Text)[] files)
    {
        var zipPath = Path.Combine(_root, $"{Guid.NewGuid():N}.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            foreach (var (path, text) in files)
            {
                using var w = new StreamWriter(zip.CreateEntry(path).Open());
                w.Write(text);
            }
        return _engine.ImportModZip(_game.Id, name, "1.0.0", zipPath);
    }

    [Fact]
    public void DisablingAMod_DoesNotOverwriteItsStoredFiles()
    {
        var big = new string('M', 2 * 1024 * 1024); // large enough to be hard linked
        File.WriteAllText(Live("art.pak"), "VANILLA");
        var mod = Import("Art", ("art.pak", big));
        Assert.True(_engine.Deploy(_game.Id).Succeeded);
        _db.ToggleMod(mod.Id);
        Assert.True(_engine.Deploy(_game.Id).Succeeded);

        Assert.Equal("VANILLA", File.ReadAllText(Live("art.pak")));
        Assert.Equal(big, File.ReadAllText(Path.Combine(mod.StagingDir, "art.pak")));
    }

    [Fact]
    public void AGameThatEditsItsSettings_DoesNotDamageTheStoredMod()
    {
        var mod = Import("Settings", ("game.ini", "shadows=1"));
        _engine.Deploy(_game.Id);
        File.WriteAllText(Live("game.ini"), "shadows=9");

        Assert.Equal("shadows=1", File.ReadAllText(Path.Combine(mod.StagingDir, "game.ini")));
        Assert.True(_engine.Deploy(_game.Id).Succeeded);
    }

    [Fact]
    public void FilesChangedAfterDeployment_AreKeptBeforeTheyAreReplaced()
    {
        Import("Settings", ("game.ini", "shadows=1"));
        _engine.Deploy(_game.Id, preferHardlink: false);
        File.WriteAllText(Live("game.ini"), "my own settings");
        Assert.True(_engine.RollbackToVanilla(_game.Id).Succeeded);

        var kept = Directory.GetFiles(Path.Combine(_root, "vault"), "*", SearchOption.AllDirectories);
        Assert.Contains(kept, f => File.ReadAllText(f) == "my own settings");
    }

    [Fact]
    public void AGameUpdateAfterRollback_IsNotReplacedByTheOldBackup()
    {
        Import("Hud", ("hud.xml", "MOD"));
        _engine.Deploy(_game.Id);
        _engine.RollbackToVanilla(_game.Id);
        File.WriteAllText(Live("hud.xml"), "VANILLA 2 (game update)");

        _engine.Deploy(_game.Id);
        _engine.RollbackToVanilla(_game.Id);
        Assert.Equal("VANILLA 2 (game update)", File.ReadAllText(Live("hud.xml")));

        _engine.RollbackToVanilla(_game.Id);
        Assert.Equal("VANILLA 2 (game update)", File.ReadAllText(Live("hud.xml")));
    }

    [Fact]
    public void ALockedFileDuringRollback_ChangesNothing()
    {
        Import("Hud", ("a.txt", "A"), ("hud.xml", "MOD"), ("z.txt", "Z"));
        _engine.Deploy(_game.Id, preferHardlink: false);
        RollbackResult? result = null;
        using (File.Open(Live("z.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try { result = _engine.RollbackToVanilla(_game.Id); } catch (IOException) { }
        }
        Assert.NotNull(result);
        Assert.False(result.Succeeded);
        Assert.Equal("A", File.ReadAllText(Live("a.txt")));
        Assert.Equal("MOD", File.ReadAllText(Live("hud.xml")));
        Assert.True(_engine.RollbackToVanilla(_game.Id).Succeeded);
        Assert.Equal("VANILLA", File.ReadAllText(Live("hud.xml")));
    }

    [Fact]
    public void AMissingGameFolder_IsReportedAndNotCreated()
    {
        Import("Hud", ("hud.xml", "MOD"));
        Directory.Delete(_gameDir, true);
        Assert.ThrowsAny<Exception>(() => _engine.Deploy(_game.Id));
        Assert.False(Directory.Exists(_gameDir));
    }

    [Fact]
    public void MovingAMod_AlwaysChangesTheOrder()
    {
        Import("A", ("a.txt", "1"));
        var b = Import("B", ("b.txt", "1"));
        Import("C", ("c.txt", "1"));
        _db.SetLoadOrder(b.Id, 1);
        Assert.Equal(["B", "A", "C"], _db.ListMods(_game.Id).Select(m => m.Name));
        Assert.Equal([1, 2, 3], _db.ListMods(_game.Id).Select(m => m.LoadOrder));
    }

    [Theory]
    [InlineData("nul.tar.gz")]
    [InlineData("folder./x.txt")]
    [InlineData("name .txt ")]
    public void NamesWindowsWouldChange_AreRefused(string name) =>
        Assert.Throws<InvalidDataException>(() => Import("Bad", (name, "x")));

    [Fact]
    public void AnArchiveWithTheSameFileTwice_IsRefusedAndLeavesNothing()
    {
        Assert.Throws<InvalidDataException>(() => Import("Twice", ("a.txt", "1"), ("A.TXT", "2")));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_root, "vault", "staging")));
    }

    [Fact]
    public void AnOverride_MustNameAModThatHasTheFile()
    {
        var mod = Import("Hud", ("hud.xml", "MOD"));
        Assert.ThrowsAny<ArgumentException>(() => _db.SetFileOverride(_game.Id, "other.txt", mod.Id));
        Assert.ThrowsAny<ArgumentException>(() => _db.SetFileOverride(_game.Id, "hud.xml", "mod-unknown"));
    }

    [Fact]
    public void DeletingAMod_DeletesItsStoredFiles()
    {
        var mod = Import("Hud", ("hud.xml", "MOD"));
        _db.DeleteMod(mod.Id);
        Assert.False(Directory.Exists(mod.StagingDir));
    }

    [Theory]
    [InlineData("a.txt")]
    [InlineData("hud.xml")]
    [InlineData("z.txt")]
    public void ACrashDuringDeployment_IsUndoneAtTheNextStart(string crashAt)
    {
        Import("Mod", ("a.txt", "A"), ("hud.xml", "MOD"), ("z.txt", "Z"));
        _engine.BeforeStep = rel => { if (rel == crashAt) throw new DeploymentEngine.SimulatedCrash(); };
        Assert.Throws<DeploymentEngine.SimulatedCrash>(() => _engine.Deploy(_game.Id));

        var next = new DeploymentEngine(_db, Path.Combine(_root, "vault"));
        Assert.Equal(1, next.RecoveredAtStart);
        Assert.Equal(["hud.xml"], Directory.GetFiles(_gameDir).Select(Path.GetFileName));
        Assert.Equal("VANILLA", File.ReadAllText(Live("hud.xml")));
        Assert.True(next.Deploy(_game.Id).Succeeded);
        Assert.True(next.RollbackToVanilla(_game.Id).Succeeded);
        Assert.Equal("VANILLA", File.ReadAllText(Live("hud.xml")));
    }

    [Fact]
    public void ACrashDuringRollback_KeepsTheModsDeployed()
    {
        Import("Mod", ("a.txt", "A"), ("hud.xml", "MOD"));
        _engine.Deploy(_game.Id);
        _engine.BeforeStep = rel => { if (rel == "hud.xml") throw new DeploymentEngine.SimulatedCrash(); };
        Assert.Throws<DeploymentEngine.SimulatedCrash>(() => _engine.RollbackToVanilla(_game.Id));

        var next = new DeploymentEngine(_db, Path.Combine(_root, "vault"));
        Assert.Equal("A", File.ReadAllText(Live("a.txt")));
        Assert.Equal("MOD", File.ReadAllText(Live("hud.xml")));
        Assert.True(next.AuditIntegrity(_game.Id).IsHealthy);
    }

    [Fact]
    public void ADamagedBackup_StopsTheRollback_UntilTheOriginalIsBack()
    {
        Import("Mod", ("a.txt", "A"), ("hud.xml", "MOD"));
        _engine.Deploy(_game.Id);
        File.WriteAllText(_db.GetVanillaBackups(_game.Id)["hud.xml"].BackupPath, "damaged");

        var result = _engine.RollbackToVanilla(_game.Id);
        Assert.False(result.Succeeded);
        Assert.Equal("backupDamaged", result.Code);
        Assert.Equal("A", File.ReadAllText(Live("a.txt")));

        File.WriteAllText(Live("hud.xml"), "VANILLA"); // repaired by the game launcher
        Assert.True(_engine.RollbackToVanilla(_game.Id).Succeeded);
        Assert.False(File.Exists(Live("a.txt")));
    }

    [Fact]
    public void LargeFilesAreLinked_AndSettingsAreCopied()
    {
        var big = new string('x', 1024 * 1024);
        Import("Mod", ("art.pak", big), ("big.ini", big), ("small.pak", "x"));
        Assert.Equal("Mixed", _engine.Deploy(_game.Id).DeployMethod);
        Assert.True(NativeFileLinker.IsSafeToLink("art.pak", big.Length));
        Assert.False(NativeFileLinker.IsSafeToLink("big.ini", big.Length));
    }

    [Fact]
    public void AVaultThatWasMoved_StillWorks()
    {
        var old = Path.Combine(_root, "portable");
        var moved = Path.Combine(_root, "moved Güneş");
        var gameDir = Path.Combine(_root, "other");
        Directory.CreateDirectory(gameDir);
        File.WriteAllText(Path.Combine(gameDir, "hud.xml"), "VANILLA");
        var zip = Path.Combine(_root, "m.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
        using (var w = new StreamWriter(z.CreateEntry("hud.xml").Open())) w.Write("MOD");
        string id;
        using (var db = new ModVaultDatabase(Path.Combine(old, "modvault.db")))
        {
            var engine = new DeploymentEngine(db, old);
            id = engine.AddGame("Portable", gameDir).Id;
            engine.ImportModZip(id, "Hud", "1.0.0", zip);
            engine.Deploy(id);
        }
        Directory.Move(old, moved);
        using (var db = new ModVaultDatabase(Path.Combine(moved, "modvault.db")))
        {
            var engine = new DeploymentEngine(db, moved);
            Assert.True(engine.AuditIntegrity(id).IsHealthy);
            Assert.True(engine.RollbackToVanilla(id).Succeeded);
        }
        Assert.Equal("VANILLA", File.ReadAllText(Path.Combine(gameDir, "hud.xml")));
    }

    [Fact]
    public void AVaultFrom10_IsUpgradedAndCanBeRolledBack()
    {
        var vault = Path.Combine(_root, "v10");
        var gameDir = Path.Combine(_root, "g10");
        Directory.CreateDirectory(Path.Combine(vault, "staging", "s"));
        Directory.CreateDirectory(Path.Combine(vault, "vanilla_backups", "g"));
        Directory.CreateDirectory(gameDir);
        var backup = Path.Combine(vault, "vanilla_backups", "g", "hud.xml");
        File.WriteAllText(backup, "VANILLA");
        File.WriteAllText(Path.Combine(vault, "staging", "s", "hud.xml"), "MOD");
        File.WriteAllText(Path.Combine(gameDir, "hud.xml"), "MOD");
        var modSha = SafeZipExtractor.ComputeFileSha256(Path.Combine(gameDir, "hud.xml"));
        var path = Path.Combine(vault, "modvault.db");
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            // The tables exactly as version 1.0.0 created them.
            cmd.CommandText = """
                CREATE TABLE games (id TEXT PRIMARY KEY, name TEXT NOT NULL, game_data_dir TEXT NOT NULL, profile_name TEXT NOT NULL DEFAULT 'Default', created_utc TEXT NOT NULL);
                CREATE TABLE mods (id TEXT PRIMARY KEY, game_id TEXT NOT NULL REFERENCES games(id) ON DELETE CASCADE, name TEXT NOT NULL, version TEXT NOT NULL, category TEXT NOT NULL DEFAULT 'General',
                    enabled INTEGER NOT NULL DEFAULT 1, load_order INTEGER NOT NULL, requires_mod TEXT NOT NULL DEFAULT '', conflicts_with TEXT NOT NULL DEFAULT '', staging_dir TEXT NOT NULL,
                    archive_sha256 TEXT NOT NULL, file_count INTEGER NOT NULL, imported_utc TEXT NOT NULL);
                CREATE TABLE mod_files (mod_id TEXT NOT NULL REFERENCES mods(id) ON DELETE CASCADE, relative_path TEXT NOT NULL, file_size INTEGER NOT NULL, sha256 TEXT NOT NULL, PRIMARY KEY (mod_id, relative_path));
                CREATE TABLE vanilla_backups (game_id TEXT NOT NULL REFERENCES games(id) ON DELETE CASCADE, relative_path TEXT NOT NULL, backup_path TEXT NOT NULL, original_sha256 TEXT NOT NULL, backed_up_utc TEXT NOT NULL, PRIMARY KEY (game_id, relative_path));
                CREATE TABLE deployment_journal (game_id TEXT NOT NULL REFERENCES games(id) ON DELETE CASCADE, relative_path TEXT NOT NULL, mod_id TEXT NOT NULL, deployed_sha256 TEXT NOT NULL, deployed_utc TEXT NOT NULL, PRIMARY KEY (game_id, relative_path));
                INSERT INTO games VALUES ('g', 'Old', $dir, 'Default', '');
                INSERT INTO mods VALUES ('m', 'g', 'Hud', '1.0.0', 'General', 1, 1, '', '', $st, 'x', 1, '');
                INSERT INTO mod_files VALUES ('m', 'hud.xml', 3, $sha);
                INSERT INTO vanilla_backups VALUES ('g', 'hud.xml', $bk, $bsha, '');
                INSERT INTO deployment_journal VALUES ('g', 'hud.xml', 'm', $sha, '');
                """;
            cmd.Parameters.AddWithValue("$dir", gameDir);
            cmd.Parameters.AddWithValue("$st", Path.Combine(vault, "staging", "s"));
            cmd.Parameters.AddWithValue("$sha", modSha);
            cmd.Parameters.AddWithValue("$bk", backup);
            cmd.Parameters.AddWithValue("$bsha", SafeZipExtractor.ComputeFileSha256(backup));
            cmd.ExecuteNonQuery();
        }
        using var db = new ModVaultDatabase(path);
        var engine = new DeploymentEngine(db, vault);
        Assert.True(engine.Deploy("g").Succeeded);
        Assert.True(engine.RollbackToVanilla("g").Succeeded);
        Assert.Equal("VANILLA", File.ReadAllText(Path.Combine(gameDir, "hud.xml")));
    }

    [Fact]
    public void UnsuitableGameFolders_AreRefused()
    {
        void Refused(string folder, string code)
        {
            var ex = Assert.ThrowsAny<Exception>(() => _engine.AddGame("X", folder));
            Assert.Equal(code, ex.Data["code"]);
        }
        Refused("relative", "folderNotFull");
        Refused(Path.Combine(_root, "nothing here"), "folderMissing");
        Refused(Path.GetPathRoot(_root)!, "folderSystem");
        Refused(Path.Combine(_root, "vault", "staging"), "folderVault");
        Refused(_root, "folderVault");
        Refused(_gameDir, "folderUsed");
    }

    [Fact]
    public void AGameWithDeployedMods_CannotBeRemoved()
    {
        var mod = Import("Hud", ("hud.xml", "MOD"));
        _engine.Deploy(_game.Id);
        Assert.Equal("rollbackFirst", Assert.Throws<ArgumentException>(() => _engine.RemoveGame(_game.Id)).Data["code"]);
        _engine.RollbackToVanilla(_game.Id);
        _engine.RemoveGame(_game.Id);
        Assert.Empty(_db.ListGames());
        Assert.False(Directory.Exists(mod.StagingDir));
        Assert.Equal("VANILLA", File.ReadAllText(Live("hud.xml")));
    }

    [Fact]
    public void TheTopFolderOfAnArchive_CanBeLeftOut()
    {
        var zip = Path.Combine(_root, "wrapped.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
            foreach (var n in new[] { "My Mod/ui/a.xml", "My Mod/b.txt" })
            {
                using var w = new StreamWriter(z.CreateEntry(n).Open());
                w.Write(n);
            }
        var mod = _engine.ImportModZip(_game.Id, "Wrapped", "1.0.0", zip, stripTopFolder: true);
        Assert.Equal(["b.txt", "ui/a.xml"], _db.GetModFiles(mod.Id).Select(f => f.RelativePath).Order());
    }

    private static byte[] Pack(object manifest)
    {
        var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(manifest);
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            using (var s = zip.CreateEntry("manifest.json").Open()) s.Write(json);
            using var w = new StreamWriter(zip.CreateEntry("SHA256SUMS.txt").Open());
            w.Write(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(json)) + "  manifest.json");
        }
        return ms.ToArray();
    }

    [Fact]
    public void AProfileWithTheSameChoiceInTwoSpellings_DoesNotBreakTheGame()
    {
        Import("Hud", ("hud.xml", "MOD"));
        ProfilePackService.ImportMvPack(_db, _game.Id, Pack(new
        {
            format = "mvpack.v1",
            mods = Array.Empty<object>(),
            overrides = new[] { new { relativePath = "hud.xml", winningModName = "Hud" }, new { relativePath = "HUD.XML", winningModName = "Hud" } }
        }));
        Assert.Equal("hud.xml", _db.ListFileOverrides(_game.Id).Single().RelativePath);
        Assert.True(_engine.Deploy(_game.Id).Succeeded);
    }

    [Fact]
    public void AProfileWithAnEndlessRule_IsRefusedAndChangesNothing()
    {
        Import("Hud", ("hud.xml", "MOD"));
        var pack = Pack(new { format = "mvpack.v1", mods = new[] { new { name = "Hud", version = "1", enabled = false, loadOrder = 1, requiresMod = "a" + new string(' ', 400_000) + "b!" } } });
        Assert.ThrowsAny<ArgumentException>(() => ProfilePackService.ImportMvPack(_db, _game.Id, pack));
        Assert.True(_db.ListMods(_game.Id).Single().Enabled);
    }

    [Fact]
    public void ReadingALongRule_TakesNoNoticeableTime()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 50; i++) DependencyResolver.ParseSpecs("a" + new string(' ', DependencyResolver.MaxRuleLength - 3) + "@!");
        Assert.True(clock.ElapsedMilliseconds < 2000, $"{clock.ElapsedMilliseconds} ms");
    }
}
