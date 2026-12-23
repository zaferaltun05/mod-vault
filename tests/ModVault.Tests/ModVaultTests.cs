using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using ModVault.App;
using ModVault.Core;
using Xunit;

namespace ModVault.Tests;

public sealed class ModVaultTests : IDisposable
{
    private readonly string _root;

    public ModVaultTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"modvault-test-{Guid.NewGuid():N}");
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

    [Fact]
    public void SafeZipExtractor_BlocksZipSlipTraversal_BeforeWritingAnything()
    {
        var evilZip = CreateZip("evil.zip", new() { ["../../../Windows/evil.dll"] = "BAD" });
        var stage = Path.Combine(_root, "stage-evil");
        Assert.Throws<InvalidDataException>(() => SafeZipExtractor.ExtractSafeZip(evilZip, stage));
        Assert.False(Directory.Exists(stage));
    }

    [Fact]
    public void ConflictDetection_VanillaBackup_AndVerifiedRollback_WorkEndToEnd()
    {
        var gameDir = Path.Combine(_root, "isolated-game", "Data");
        Directory.CreateDirectory(Path.Combine(gameDir, "ui"));
        var hudPath = Path.Combine(gameDir, "ui", "hud.xml");
        File.WriteAllText(hudPath, "VANILLA_HUD_ORIGINAL");

        using var db = new ModVaultDatabase(Path.Combine(_root, "mv.db"));
        var engine = new DeploymentEngine(db, Path.Combine(_root, "vault"));
        var game = db.AddGame("Isolated RPG", gameDir, "TestProfile");

        var z1 = CreateZip("m1.zip", new() { ["ui/hud.xml"] = "MOD1_HUD", ["scripts/a.lua"] = "A" });
        var z2 = CreateZip("m2.zip", new() { ["ui/hud.xml"] = "MOD2_HUD_WINNER" });

        var m1 = engine.ImportModZip(game.Id, "Mod Alpha", "1.0", z1);
        var m2 = engine.ImportModZip(game.Id, "Mod Beta", "2.0", z2, requiresMod: "MissingDep");

        var plan = engine.BuildPlan(game.Id);
        Assert.Single(plan.Conflicts);
        Assert.Equal("Mod Beta", plan.Conflicts[0].WinningModName);
        Assert.Single(plan.Warnings);
        Assert.Contains("MissingDep", plan.Warnings[0].Message);

        var dep = engine.Deploy(game.Id);
        Assert.True(dep.Succeeded);
        Assert.Equal(1, dep.VanillaFilesBackedUp);
        Assert.Equal("MOD2_HUD_WINNER", File.ReadAllText(hudPath));
        Assert.True(File.Exists(Path.Combine(gameDir, "scripts", "a.lua")));

        // Rollback must remove mod-only files AND restore byte-exact vanilla file!
        var rb = engine.RollbackToVanilla(game.Id);
        Assert.True(rb.Succeeded);
        Assert.Equal(1, rb.VanillaFilesRestored);
        Assert.Equal("VANILLA_HUD_ORIGINAL", File.ReadAllText(hudPath));
        Assert.False(File.Exists(Path.Combine(gameDir, "scripts", "a.lua")));
    }

    [Fact]
    public async Task LocalWebServer_SecurityAndLocaleParity()
    {
        var webRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "wwwroot"));
        var en = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(webRoot, "locales", "en.json")))!;
        var tr = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(webRoot, "locales", "tr.json")))!;
        Assert.Equal(en.Keys.OrderBy(k => k), tr.Keys.OrderBy(k => k));

        using var db = new ModVaultDatabase(Path.Combine(_root, "srv.db"));
        var engine = new DeploymentEngine(db, Path.Combine(_root, "srv-vault"));
        using var srv = new LocalWebServer(db, engine, Path.Combine(_root, "srv-vault"), webRoot, port: 0);
        srv.Start();

        using var http = new HttpClient();
        var st = await http.GetAsync($"{srv.BaseUrl}/api/state");
        Assert.Equal(HttpStatusCode.OK, st.StatusCode);

        using var evil = new HttpRequestMessage(HttpMethod.Post, $"{srv.BaseUrl}/api/seed-sample")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
        evil.Headers.Add("Origin", "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(evil)).StatusCode);

        using var badCt = new HttpRequestMessage(HttpMethod.Post, $"{srv.BaseUrl}/api/seed-sample")
        {
            Content = new StringContent("plain", Encoding.UTF8, "text/plain")
        };
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await http.SendAsync(badCt)).StatusCode);
    }
}
