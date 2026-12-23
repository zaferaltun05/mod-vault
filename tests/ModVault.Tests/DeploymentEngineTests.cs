using System.IO.Compression;
using System.Text;
using ModVault.Core;
using Xunit;

namespace ModVault.Tests;

public sealed class DeploymentEngineTests : IDisposable
{
    private readonly string _root;

    public DeploymentEngineTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"mv-eng-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            try { Directory.Delete(_root, recursive: true); } catch { }
        }
    }

    private string CreateZip(string name, Dictionary<string, string> entries)
    {
        var path = Path.Combine(_root, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (k, v) in entries)
        {
            var e = zip.CreateEntry(k);
            using var w = new StreamWriter(e.Open(), Encoding.UTF8);
            w.Write(v);
        }
        return path;
    }

    private (ModVaultDatabase Db, DeploymentEngine Engine, GameEntry Game, string GameDir) CreateEnv()
    {
        var gameDir = Path.Combine(_root, "game", "Data");
        Directory.CreateDirectory(Path.Combine(gameDir, "config"));
        Directory.CreateDirectory(Path.Combine(gameDir, "ui"));
        File.WriteAllText(Path.Combine(gameDir, "config", "graphics.ini"), "[Display]\nShadows=Medium\n");
        File.WriteAllText(Path.Combine(gameDir, "ui", "hud.xml"), "<hud>VANILLA</hud>");

        var db = new ModVaultDatabase(Path.Combine(_root, "mv.db"));
        var engine = new DeploymentEngine(db, Path.Combine(_root, "vault"));
        var game = db.AddGame("Test RPG", gameDir, "Default");
        return (db, engine, game, gameDir);
    }

    [Fact]
    public void ConflictDetection_VanillaBackup_AndVerifiedRollback_WorkEndToEnd()
    {
        var (db, engine, game, gameDir) = CreateEnv();
        using var _ = db;

        var z1 = CreateZip("m1.zip", new() { ["ui/hud.xml"] = "<hud>MOD1</hud>", ["scripts/a.lua"] = "A" });
        var z2 = CreateZip("m2.zip", new() { ["ui/hud.xml"] = "<hud>MOD2_WIN</hud>" });

        engine.ImportModZip(game.Id, "Mod Alpha", "1.0.0", z1);
        engine.ImportModZip(game.Id, "Mod Beta", "2.0.0", z2, requiresMod: "MissingDep >=1.0.0");

        var plan = engine.BuildPlan(game.Id);
        Assert.Single(plan.Conflicts);
        Assert.Equal("Mod Beta", plan.Conflicts[0].WinningModName);
        Assert.Single(plan.Warnings);

        var dep = engine.Deploy(game.Id);
        Assert.True(dep.Succeeded);
        Assert.Equal(1, dep.VanillaFilesBackedUp);
        Assert.Equal("<hud>MOD2_WIN</hud>", File.ReadAllText(Path.Combine(gameDir, "ui", "hud.xml")));
        Assert.True(File.Exists(Path.Combine(gameDir, "scripts", "a.lua")));

        var rb = engine.RollbackToVanilla(game.Id);
        Assert.True(rb.Succeeded);
        Assert.Equal(1, rb.VanillaFilesRestored);
        Assert.Equal("<hud>VANILLA</hud>", File.ReadAllText(Path.Combine(gameDir, "ui", "hud.xml")));
        Assert.False(File.Exists(Path.Combine(gameDir, "scripts", "a.lua")));
    }

    [Fact]
    public void PerFileConflictOverride_OverridesLoadOrderAndCanBeCleared()
    {
        var (db, engine, game, gameDir) = CreateEnv();
        using var _ = db;

        var m1 = engine.ImportModZip(game.Id, "HDPack", "1.0.0", CreateZip("hd.zip", new() { ["config/graphics.ini"] = "HD_INI" }));
        var m2 = engine.ImportModZip(game.Id, "DarkUI", "2.0.0", CreateZip("ui.zip", new() { ["config/graphics.ini"] = "UI_INI" }));

        // By load order, m2 wins. Override to m1!
        db.SetFileOverride(game.Id, "config/graphics.ini", m1.Id);
        var plan = engine.BuildPlan(game.Id);
        Assert.True(plan.Conflicts[0].IsOverridden);
        Assert.Equal(m1.Id, plan.Conflicts[0].WinningModId);
        Assert.Equal(1, plan.OverriddenConflictCount);

        engine.Deploy(game.Id);
        Assert.Equal("HD_INI", File.ReadAllText(Path.Combine(gameDir, "config", "graphics.ini")));

        // Clear override -> m2 wins again on redeploy
        db.ClearFileOverride(game.Id, "config/graphics.ini");
        engine.Deploy(game.Id);
        Assert.Equal("UI_INI", File.ReadAllText(Path.Combine(gameDir, "config", "graphics.ini")));
    }

    [Fact]
    public void MidDeployIoFailure_TriggersAutomaticFullRollbackAndPreservesVanilla()
    {
        var (db, engine, game, gameDir) = CreateEnv();
        using var _ = db;

        var z1 = CreateZip("atomic.zip", new()
        {
            ["config/graphics.ini"] = "MOD_GRAPHICS_SHOULD_ROLLBACK",
            ["scripts/first.lua"] = "FIRST_FILE",
            ["scripts/second_fail.lua"] = "FAIL_TRIGGER"
        });
        engine.ImportModZip(game.Id, "AtomicPack", "1.0.0", z1);

        engine.BeforeStep = rel => { if (rel == "scripts/second_fail.lua") throw new IOException("Simulated failure."); };
        var dep = engine.Deploy(game.Id, preferHardlink: false);
        Assert.False(dep.Succeeded);
        Assert.True(dep.RolledBackOnError);

        // Vanilla file must be byte-exact intact, and partial mod files must be removed!
        Assert.Equal("[Display]\nShadows=Medium\n", File.ReadAllText(Path.Combine(gameDir, "config", "graphics.ini")));
        Assert.False(File.Exists(Path.Combine(gameDir, "scripts", "first.lua")));
        Assert.False(File.Exists(Path.Combine(gameDir, "scripts", "second_fail.lua")));

        var txs = db.ListTransactions(game.Id);
        Assert.NotEmpty(txs);
        Assert.Equal("RolledBack", txs[0].Status);
    }

    [Fact]
    public void Deploy_WithHardlinkPreference_SucceedsAndRecordsMethod()
    {
        var (db, engine, game, gameDir) = CreateEnv();
        using var _ = db;

        engine.ImportModZip(game.Id, "LinkMod", "1.0.0", CreateZip("link.zip", new() { ["scripts/link.lua"] = "return true" }));
        var dep = engine.Deploy(game.Id, preferHardlink: true);
        Assert.True(dep.Succeeded);
        Assert.Contains(dep.DeployMethod, new[] { "Hardlink", "Copy", "Mixed" });
        Assert.Equal("return true", File.ReadAllText(Path.Combine(gameDir, "scripts", "link.lua")));
    }

    [Fact]
    public void IntegrityAudit_PassesWhenHealthy()
    {
        var (db, engine, game, _) = CreateEnv();
        using var _ = db;

        engine.ImportModZip(game.Id, "CleanMod", "1.0.0", CreateZip("clean.zip", new() { ["ui/hud.xml"] = "<hud>CLEAN</hud>" }));
        engine.Deploy(game.Id);

        var audit = engine.AuditIntegrity(game.Id);
        Assert.True(audit.IsHealthy);
        Assert.Empty(audit.Issues);
        Assert.Equal(1, audit.StagedChecked);
        Assert.Equal(1, audit.DeployedChecked);
        Assert.Equal(1, audit.VanillaChecked);
    }

    [Fact]
    public void IntegrityAudit_AndPlan_DetectExternalGamePatchDrift()
    {
        var (db, engine, game, gameDir) = CreateEnv();
        using var _ = db;

        engine.ImportModZip(game.Id, "CleanMod", "1.0.0", CreateZip("clean2.zip", new() { ["ui/hud.xml"] = "<hud>CLEAN</hud>" }));
        engine.Deploy(game.Id, preferHardlink: false);

        // Simulate external game update overwriting deployed file
        File.WriteAllText(Path.Combine(gameDir, "ui", "hud.xml"), "<hud>EXTERNAL_PATCH</hud>");

        var plan = engine.BuildPlan(game.Id);
        Assert.Contains("ui/hud.xml", plan.ExternalDriftPaths);

        var audit = engine.AuditIntegrity(game.Id);
        Assert.False(audit.IsHealthy);
        Assert.Contains(audit.Issues, i => i.Contains("drift", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void IntegrityAudit_DetectsCorruptedStagedFile()
    {
        var (db, engine, game, _) = CreateEnv();
        using var _ = db;

        var mod = engine.ImportModZip(game.Id, "TamperMod", "1.0.0", CreateZip("tamp.zip", new() { ["scripts/x.lua"] = "ORIG" }));
        File.WriteAllText(Path.Combine(mod.StagingDir, "scripts", "x.lua"), "TAMPERED_BYTES");

        var audit = engine.AuditIntegrity(game.Id);
        Assert.False(audit.IsHealthy);
        Assert.Contains(audit.Issues, i => i.Contains("Staged SHA-256 mismatch", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AutoSortLoadOrder_ReordersModsTopologicallyInDatabase()
    {
        var (db, engine, game, _) = CreateEnv();
        using var _ = db;

        var top = engine.ImportModZip(game.Id, "TopUI", "1.0.0", CreateZip("top.zip", new() { ["a.txt"] = "1" }), requiresMod: "BaseLib >=1.0.0");
        var baseMod = engine.ImportModZip(game.Id, "BaseLib", "1.5.0", CreateZip("base.zip", new() { ["b.txt"] = "2" }));

        // Currently TopUI is #1, BaseLib is #2
        var sort = engine.AutoSortLoadOrder(game.Id);
        Assert.True(sort.Succeeded);

        var ordered = db.ListMods(game.Id);
        Assert.Equal("BaseLib", ordered[0].Name);
        Assert.Equal("TopUI", ordered[1].Name);
    }

    [Fact]
    public void AutoSortLoadOrder_FailsSafelyOnDependencyCycle()
    {
        var (db, engine, game, _) = CreateEnv();
        using var _ = db;

        engine.ImportModZip(game.Id, "CycA", "1.0.0", CreateZip("ca.zip", new() { ["a.txt"] = "1" }), requiresMod: "CycB");
        engine.ImportModZip(game.Id, "CycB", "1.0.0", CreateZip("cb.zip", new() { ["b.txt"] = "2" }), requiresMod: "CycA");

        var sort = engine.AutoSortLoadOrder(game.Id);
        Assert.False(sort.Succeeded);
        Assert.True(sort.HasCycle);
    }

    [Fact]
    public void CompareConflictingFile_DiffsTwoModsAndVanilla()
    {
        var (db, engine, game, _) = CreateEnv();
        using var _ = db;

        var m1 = engine.ImportModZip(game.Id, "ModOne", "1.0.0", CreateZip("d1.zip", new() { ["config/graphics.ini"] = "[Display]\nShadows=High\n" }));
        var m2 = engine.ImportModZip(game.Id, "ModTwo", "2.0.0", CreateZip("d2.zip", new() { ["config/graphics.ini"] = "[Display]\nShadows=Ultra\nBloom=false\n" }));

        var diffMods = engine.CompareConflictingFile(game.Id, "config/graphics.ini", m1.Id, m2.Id);
        Assert.False(diffMods.IsBinary);
        Assert.Equal(1, diffMods.ChangedCount);
        Assert.Equal(1, diffMods.AddedCount);

        var diffVanilla = engine.CompareConflictingFile(game.Id, "config/graphics.ini", "vanilla", m1.Id);
        Assert.Equal(1, diffVanilla.ChangedCount);
    }

    [Fact]
    public void MvPack_ExportAndImport_RestoresOrderEnabledAndOverrides()
    {
        var (db, engine, game, _) = CreateEnv();
        using var _ = db;

        var m1 = engine.ImportModZip(game.Id, "ModOne", "1.0.0", CreateZip("p1.zip", new() { ["config/graphics.ini"] = "ONE" }));
        var m2 = engine.ImportModZip(game.Id, "ModTwo", "2.0.0", CreateZip("p2.zip", new() { ["config/graphics.ini"] = "TWO" }));
        db.SetFileOverride(game.Id, "config/graphics.ini", m1.Id);

        var packBytes = ProfilePackService.ExportMvPack(db, game.Id);
        Assert.True(packBytes.Length > 100);

        // Mutate state: flip order, disable m2, clear override
        db.SetLoadOrder(m1.Id, 5);
        db.ToggleMod(m2.Id);
        db.ClearFileOverride(game.Id, "config/graphics.ini");

        var imp = ProfilePackService.ImportMvPack(db, game.Id, packBytes);
        Assert.True(imp.Succeeded);
        Assert.Equal(2, imp.ModsMatched);
        Assert.Equal(1, imp.OverridesApplied);
        Assert.Empty(imp.MissingMods);

        var modsAfter = db.ListMods(game.Id);
        Assert.Equal("ModOne", modsAfter[0].Name);
        Assert.True(modsAfter[1].Enabled);
        Assert.Single(db.ListFileOverrides(game.Id));
    }

    [Fact]
    public void MvPack_RejectsTamperedManifestSha256()
    {
        var (db, engine, game, _) = CreateEnv();
        using var _ = db;

        engine.ImportModZip(game.Id, "ModOne", "1.0.0", CreateZip("t1.zip", new() { ["a.txt"] = "1" }));
        var packBytes = ProfilePackService.ExportMvPack(db, game.Id);

        // Tamper with manifest.json inside the zip without updating SHA256SUMS.txt
        using var ms = new MemoryStream();
        ms.Write(packBytes);
        ms.Position = 0;
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
        {
            var e = zip.GetEntry("manifest.json")!;
            e.Delete();
            var ne = zip.CreateEntry("manifest.json");
            using var w = new StreamWriter(ne.Open(), Encoding.UTF8);
            w.Write("{\"format\":\"mvpack-v1\",\"tampered\":true}");
        }

        Assert.Throws<InvalidDataException>(() => ProfilePackService.ImportMvPack(db, game.Id, ms.ToArray()));
    }

    [Fact]
    public void MvPack_RejectsZipSlipEntry()
    {
        var (db, _, game, _) = CreateEnv();
        using var _ = db;

        var badZipPath = CreateZip("evil-pack.mvpack", new() { ["../escape.txt"] = "bad" });
        Assert.Throws<InvalidDataException>(() => ProfilePackService.ImportMvPack(db, game.Id, File.ReadAllBytes(badZipPath)));
    }

    [Fact]
    public void StaleModFiles_AreRemovedWhenModIsDisabledAndRedeployed()
    {
        var (db, engine, game, gameDir) = CreateEnv();
        using var _ = db;

        var m1 = engine.ImportModZip(game.Id, "TempMod", "1.0.0", CreateZip("stale.zip", new() { ["scripts/temp.lua"] = "TEMP" }));
        engine.Deploy(game.Id);
        Assert.True(File.Exists(Path.Combine(gameDir, "scripts", "temp.lua")));

        db.ToggleMod(m1.Id);
        var dep2 = engine.Deploy(game.Id);
        Assert.True(dep2.Succeeded);
        Assert.Equal(1, dep2.StaleFilesRemoved);
        Assert.False(File.Exists(Path.Combine(gameDir, "scripts", "temp.lua")));
    }

    [Fact]
    public async Task ConcurrentDatabaseAndPlanReads_AreThreadSafe()
    {
        var (db, engine, game, _) = CreateEnv();
        using var _ = db;

        engine.ImportModZip(game.Id, "ConcA", "1.0.0", CreateZip("ca1.zip", new() { ["config/graphics.ini"] = "A" }));
        engine.ImportModZip(game.Id, "ConcB", "1.0.0", CreateZip("cb1.zip", new() { ["config/graphics.ini"] = "B" }));

        var tasks = Enumerable.Range(0, 16).Select(_ => Task.Run(() =>
        {
            var plan = engine.BuildPlan(game.Id);
            Assert.Single(plan.Conflicts);
            var mods = db.ListMods(game.Id);
            Assert.Equal(2, mods.Count);
        }));

        await Task.WhenAll(tasks);
    }
}
