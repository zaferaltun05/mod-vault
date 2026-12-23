using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using ModVault.App;
using ModVault.Core;
using Xunit;

namespace ModVault.Tests;

/// <summary>Guards against the faults that the independent review of 1.1.0 found.</summary>
public sealed class ReviewFindingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"mv-review-{Guid.NewGuid():N}");
    private readonly string _vault;
    private readonly string _gameDir;
    private readonly ModVaultDatabase _db;
    private readonly DeploymentEngine _engine;
    private readonly GameEntry _game;

    public ReviewFindingsTests()
    {
        _vault = Path.Combine(_root, "vault");
        _gameDir = Path.Combine(_root, "game");
        Directory.CreateDirectory(_gameDir);
        File.WriteAllText(Live("game.ini"), "VANILLA");
        _db = new ModVaultDatabase(Path.Combine(_root, "mv.db"));
        _engine = new DeploymentEngine(_db, _vault);
        _game = _engine.AddGame("Test", _gameDir);
    }

    public void Dispose()
    {
        _db.Dispose();
        foreach (var file in Directory.GetFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private string Live(string rel) => Path.Combine(_gameDir, rel);
    private static bool IsReadOnly(string path) => File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly);
    private static void MakeReadOnly(string path) => File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);

    private ModEntry Import(string name, string requires, params (string Path, string Text)[] files)
    {
        var zipPath = Path.Combine(_root, $"{Guid.NewGuid():N}.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            foreach (var (path, text) in files)
            {
                using var w = new StreamWriter(zip.CreateEntry(path).Open());
                w.Write(text);
            }
        return _engine.ImportModZip(_game.Id, name, "1.0.0", zipPath, requiresMod: requires);
    }

    [Fact]
    public void ReadOnlyGameFiles_CanBeReplacedAndRestored_AndStayReadOnly()
    {
        MakeReadOnly(Live("game.ini"));
        Import("Settings", "", ("game.ini", "MOD"), ("new.txt", "ADDED"));

        Assert.True(_engine.Deploy(_game.Id).Succeeded);
        Assert.Equal("MOD", File.ReadAllText(Live("game.ini")));
        Assert.True(IsReadOnly(Live("game.ini")));

        MakeReadOnly(Live("new.txt"));
        Assert.True(_engine.RollbackToVanilla(_game.Id).Succeeded);
        Assert.Equal("VANILLA", File.ReadAllText(Live("game.ini")));
        Assert.True(IsReadOnly(Live("game.ini")));
        Assert.False(File.Exists(Live("new.txt")));
    }

    [Fact]
    public void ALargeReadOnlyFile_IsNotLinked_SoTheStoredModStaysWritable()
    {
        File.WriteAllText(Live("art.pak"), "VANILLA");
        MakeReadOnly(Live("art.pak"));
        var mod = Import("Art", "", ("art.pak", new string('M', 2 * 1024 * 1024)));
        Assert.True(_engine.Deploy(_game.Id).Succeeded);
        Assert.False(IsReadOnly(Path.Combine(mod.StagingDir, "art.pak")));
    }

    [Fact]
    public void AFailureAfterAReadOnlyFile_PutsItBackReadOnly()
    {
        File.WriteAllText(Live("a.ini"), "VANILLA A");
        MakeReadOnly(Live("a.ini"));
        Import("Settings", "", ("a.ini", "MOD A"), ("z.ini", "MOD Z"));
        _engine.BeforeStep = rel => { if (rel == "z.ini") throw new IOException("disk full"); };

        Assert.False(_engine.Deploy(_game.Id).Succeeded);
        Assert.Equal("VANILLA A", File.ReadAllText(Live("a.ini")));
        Assert.True(IsReadOnly(Live("a.ini")));
    }

    [Theory]
    [InlineData("SkyUI 5")]
    [InlineData("DX11")]
    [InlineData("Patch 2.1")]
    public void NamesThatEndInDigits_AreFoundAsRequirements(string name)
    {
        var later = Import("HUD Addon", name, ("hud.xml", "HUD"));
        var first = Import(name, "", ("base.xml", "BASE"));

        var result = _engine.AutoSortLoadOrder(_game.Id);
        Assert.Empty(result.Warnings);
        Assert.Equal([first.Id, later.Id], result.OrderedModIds);
    }

    [Theory]
    [InlineData("DX11", "DX11", null)]
    [InlineData("DX11 2.0", "DX11", "2.0")]
    [InlineData("SkyUI 5 >=5.1", "SkyUI 5", ">=5.1")]
    [InlineData("Core Framework 1.2.0", "Core Framework", "1.2.0")]
    [InlineData("Core@1.2", "Core", "1.2")]
    [InlineData("Core @ ^1.2", "Core", "^1.2")]
    [InlineData("Core>=1.2", "Core", ">=1.2")]
    public void NameAndVersion_AreSeparated(string rule, string name, string? range) =>
        Assert.Equal(new DependencyResolver.DependencySpec(name, range), DependencyResolver.ParseSpecs(rule).Single());

    [Fact]
    public async Task AModCannotBeDeleted_WhileItIsBeingApplied()
    {
        var mod = Import("Settings", "", ("game.ini", "MOD"));
        using var applying = new ManualResetEventSlim();
        using var goOn = new ManualResetEventSlim();
        _engine.BeforeStep = _ => { applying.Set(); goOn.Wait(TimeSpan.FromSeconds(20)); };

        var deploy = Task.Run(() => _engine.Deploy(_game.Id));
        Assert.True(applying.Wait(TimeSpan.FromSeconds(20)));
        var delete = Task.Run(() => _engine.DeleteMod(mod.Id));
        await Task.WhenAny(delete, Task.Delay(300));
        var waited = !delete.IsCompleted;
        goOn.Set();

        Assert.True((await deploy).Succeeded);
        Assert.True(await delete);
        Assert.True(waited);
    }

    [Fact]
    public async Task TwoRequestsForTheSample_CreateItOnce()
    {
        var root = Path.Combine(_root, "server");
        using var db = new ModVaultDatabase(Path.Combine(root, "srv.db"));
        using var server = new LocalWebServer(db, new DeploymentEngine(db, root), root, Path.Combine(AppContext.BaseDirectory, "wwwroot"));
        server.Start();
        using var http = Client(server);
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => http.PostAsync("/api/seed-sample", null)));

        Assert.All(answers, a => Assert.Equal(HttpStatusCode.Created, a.StatusCode));
        Assert.Single(db.ListGames());
        Assert.Equal(3, db.ListMods(db.ListGames()[0].Id).Count);
    }

    [Fact]
    public async Task TheSameFolder_CannotBeAddedTwiceAtTheSameTime()
    {
        var folder = Path.Combine(_root, "second");
        Directory.CreateDirectory(folder);
        using var start = new ManualResetEventSlim();
        var tries = Enumerable.Range(0, 8).Select(i => Task.Run(() =>
        {
            start.Wait();
            try { _engine.AddGame($"Game {i}", folder); return 1; } catch (ArgumentException) { return 0; }
        })).ToArray();
        start.Set();
        Assert.Equal(1, (await Task.WhenAll(tries)).Sum());
    }

    [Fact]
    public async Task ACircleOfRules_IsReportedWithItsOwnCode()
    {
        Import("A", "B", ("a.txt", "A"));
        Import("B", "A", ("b.txt", "B"));
        using var server = new LocalWebServer(_db, _engine, _vault, Path.Combine(AppContext.BaseDirectory, "wwwroot"));
        server.Start();
        using var http = Client(server);
        var answer = await http.PostAsync($"/api/games/{_game.Id}/autosort", null);

        Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode);
        using var json = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
        Assert.Equal("cycle", json.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public void ACopiedVaultFrom10_DoesNotDeleteFilesOfTheOriginal()
    {
        var original = Path.Combine(_root, "original");
        var copy = Path.Combine(_root, "copy");
        foreach (var place in new[] { original, copy })
        {
            Directory.CreateDirectory(Path.Combine(place, "staging", "s"));
            File.WriteAllText(Path.Combine(place, "staging", "s", "hud.xml"), "MOD");
        }
        using var db = new ModVaultDatabase(Path.Combine(copy, "modvault.db"));
        var engine = new DeploymentEngine(db, copy);
        var gameDir = Path.Combine(_root, "game10");
        Directory.CreateDirectory(gameDir);
        var game = engine.AddGame("Old", gameDir);
        // Version 1.0.0 stored full paths; after copying the folder they point to the original vault.
        var mod = db.InsertMod(game.Id, "Hud", "1.0.0", "", "", "", Path.Combine(original, "staging", "s"), "x", [("hud.xml", 3, "x")]);

        Assert.True(engine.DeleteMod(mod.Id));
        Assert.True(File.Exists(Path.Combine(original, "staging", "s", "hud.xml")));
        Assert.False(Directory.Exists(Path.Combine(copy, "staging", "s")));
    }

    private static HttpClient Client(LocalWebServer server)
    {
        var http = new HttpClient { BaseAddress = new Uri(server.BaseUrl) };
        http.DefaultRequestHeaders.Add("X-ModVault-Key", server.LaunchUrl.Split("#key=")[1]);
        return http;
    }
}
