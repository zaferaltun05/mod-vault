using System.Net;
using System.Text;
using System.Text.Json;
using ModVault.App;
using ModVault.Core;
using Xunit;

namespace ModVault.Tests;

public sealed class LocalWebServerTests : IDisposable
{
    private readonly string _root;
    private readonly string _webRoot;

    public LocalWebServerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"mv-srv-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        _webRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "wwwroot"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            try { Directory.Delete(_root, recursive: true); } catch { }
        }
    }

    private (ModVaultDatabase Db, DeploymentEngine Engine, LocalWebServer Server) StartServer()
    {
        var db = new ModVaultDatabase(Path.Combine(_root, "srv.db"));
        var vault = Path.Combine(_root, "vault");
        var engine = new DeploymentEngine(db, vault);
        var srv = new LocalWebServer(db, engine, vault, _webRoot, port: 0);
        srv.Start();
        return (db, engine, srv);
    }

    [Fact]
    public void LocaleFiles_Have100PercentKeyParityAndNonEmptyValues()
    {
        var en = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(_webRoot, "locales", "en.json")))!;
        var tr = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(_webRoot, "locales", "tr.json")))!;

        Assert.True(en.Count >= 30);
        Assert.Equal(en.Keys.OrderBy(k => k), tr.Keys.OrderBy(k => k));
        Assert.All(en.Values, v => Assert.False(string.IsNullOrWhiteSpace(v)));
        Assert.All(tr.Values, v => Assert.False(string.IsNullOrWhiteSpace(v)));
    }

    [Fact]
    public async Task ApiState_ReturnsVersion110AndSecurityHeaders()
    {
        var (db, _, srv) = StartServer();
        using var _1 = db;
        using var _2 = srv;
        using var http = SignedIn(srv);

        var res = await http.GetAsync($"{srv.BaseUrl}/api/state");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("nosniff", res.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-referrer", res.Headers.GetValues("Referrer-Policy").Single());

        var json = await res.Content.ReadAsStringAsync();
        Assert.Contains("\"version\":\"1.1.0\"", json);
    }

    [Fact]
    public async Task ValuesOfTheWrongKind_AreABadRequest()
    {
        var (db, _, srv) = StartServer();
        using var _1 = db;
        using var _2 = srv;
        using var http = SignedIn(srv);
        await http.PostAsync($"{srv.BaseUrl}/api/seed-sample", new StringContent("{}", Encoding.UTF8, "application/json"));
        var mod = db.ListMods(db.ListGames()[0].Id)[0];

        foreach (var body in new[] { "[]", "null", "1", "{}", "{\"loadOrder\":null}", "{\"loadOrder\":\"2\"}", "{\"loadOrder\":1.5}", "{\"loadOrder\":[]}" })
        {
            var res = await http.PostAsync($"{srv.BaseUrl}/api/mods/{mod.Id}/order", new StringContent(body, Encoding.UTF8, "application/json"));
            Assert.True(res.StatusCode == HttpStatusCode.BadRequest, $"{body}: {res.StatusCode}");
        }
        // Half of a character that needs two: valid JSON, but not a text.
        var half = await http.PostAsync($"{srv.BaseUrl}/api/games", new StringContent("{\"name\":\"\\ud800\"}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, half.StatusCode);
        Assert.Equal(mod.LoadOrder, db.GetMod(mod.Id)!.LoadOrder);
    }

    [Theory]
    [InlineData("/", 200), InlineData("/app.js", 200), InlineData("/nothing.js", 404), InlineData("//", 400), InlineData("/api/state", 405)]
    public async Task HeadRequests_GetAnAnswerWithoutABody(string path, int status)
    {
        var (db, _, srv) = StartServer();
        using var _1 = db;
        using var _2 = srv;
        using var http = SignedIn(srv);
        http.Timeout = TimeSpan.FromSeconds(5);
        var res = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, srv.BaseUrl + path));
        Assert.Equal(status, (int)res.StatusCode);
    }

    [Fact]
    public async Task CrossOriginPost_IsBlockedWith403()
    {
        var (db, _, srv) = StartServer();
        using var _1 = db;
        using var _2 = srv;
        using var http = SignedIn(srv);

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{srv.BaseUrl}/api/seed-sample")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
        req.Headers.Add("Origin", "https://attacker.example");
        var res = await http.SendAsync(req);
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact]
    public async Task NonJsonContentTypePost_IsBlockedWith415()
    {
        var (db, _, srv) = StartServer();
        using var _1 = db;
        using var _2 = srv;
        using var http = SignedIn(srv);

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{srv.BaseUrl}/api/seed-sample")
        {
            Content = new StringContent("plain=text", Encoding.UTF8, "text/plain")
        };
        var res = await http.SendAsync(req);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, res.StatusCode);
    }

    [Fact]
    public async Task MalformedJsonBody_Returns400()
    {
        var (db, _, srv) = StartServer();
        using var _1 = db;
        using var _2 = srv;
        using var http = SignedIn(srv);

        var res = await http.PostAsync($"{srv.BaseUrl}/api/games",
            new StringContent("{broken-json", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task StaticPathTraversal_IsBlocked()
    {
        var (db, _, srv) = StartServer();
        using var _1 = db;
        using var _2 = srv;
        using var http = SignedIn(srv);

        var res = await http.GetAsync($"{srv.BaseUrl}/..%5C..%5CModVault.App.dll");
        Assert.Contains(res.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.Forbidden, HttpStatusCode.NotFound });
    }

    [Fact]
    public async Task FullV11ApiWorkflow_SeedAutoSortOverrideDiffAuditMvPackRollback()
    {
        var (db, _, srv) = StartServer();
        using var _1 = db;
        using var _2 = srv;
        using var http = SignedIn(srv);

        // 1. Seed sample
        var seedRes = await http.PostAsync($"{srv.BaseUrl}/api/seed-sample", new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, seedRes.StatusCode);

        var stateDoc = JsonDocument.Parse(await http.GetStringAsync($"{srv.BaseUrl}/api/state"));
        var gameObj = stateDoc.RootElement.GetProperty("games")[0];
        var gameId = gameObj.GetProperty("game").GetProperty("id").GetString()!;
        var mods = gameObj.GetProperty("mods");
        var hdId = mods[1].GetProperty("id").GetString()!;
        var darkId = mods[2].GetProperty("id").GetString()!;

        // 2. Auto-sort
        var sortRes = await http.PostAsync($"{srv.BaseUrl}/api/games/{gameId}/autosort", new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, sortRes.StatusCode);

        // 3. Per-file override
        var ovRes = await http.PostAsync($"{srv.BaseUrl}/api/games/{gameId}/overrides",
            new StringContent(JsonSerializer.Serialize(new { relativePath = "config/graphics.ini", winningModId = hdId }), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, ovRes.StatusCode);

        // 4. Side-by-side diff
        var diffRes = await http.PostAsync($"{srv.BaseUrl}/api/games/{gameId}/diff",
            new StringContent(JsonSerializer.Serialize(new { relativePath = "config/graphics.ini", leftModId = hdId, rightModId = darkId }), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, diffRes.StatusCode);
        var diffJson = await diffRes.Content.ReadAsStringAsync();
        Assert.Contains("Shadows=Ultra", diffJson);
        Assert.Contains("Shadows=High", diffJson);

        // 5. Integrity audit
        var auditRes = await http.PostAsync($"{srv.BaseUrl}/api/games/{gameId}/audit", new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, auditRes.StatusCode);
        Assert.Contains("\"isHealthy\":true", await auditRes.Content.ReadAsStringAsync());

        // 6. Export .mvpack & re-import via POST
        var packBytes = await http.GetByteArrayAsync($"{srv.BaseUrl}/api/games/{gameId}/mvpack");
        Assert.True(packBytes.Length > 100);
        var impRes = await http.PostAsync($"{srv.BaseUrl}/api/games/{gameId}/mvpack",
            new StringContent(JsonSerializer.Serialize(new { packBase64 = Convert.ToBase64String(packBytes) }), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, impRes.StatusCode);
        Assert.Contains("\"succeeded\":true", await impRes.Content.ReadAsStringAsync());

        // 7. Rollback to vanilla
        var rbRes = await http.PostAsync($"{srv.BaseUrl}/api/games/{gameId}/rollback", new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, rbRes.StatusCode);
        Assert.Contains("\"vanillaFilesRestored\":2", await rbRes.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task UnknownApiRoute_Returns404()
    {
        var (db, _, srv) = StartServer();
        using var _1 = db;
        using var _2 = srv;
        using var http = SignedIn(srv);

        var res = await http.GetAsync($"{srv.BaseUrl}/api/does-not-exist");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task ConcurrentGetStateRequests_AllReturn200()
    {
        var (db, _, srv) = StartServer();
        using var _1 = db;
        using var _2 = srv;
        using var http = SignedIn(srv);

        var calls = Enumerable.Range(0, 12).Select(_ => http.GetAsync($"{srv.BaseUrl}/api/state"));
        var responses = await Task.WhenAll(calls);
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
    }

    private static HttpClient SignedIn(LocalWebServer srv)
    {
        var http = new HttpClient();
        http.DefaultRequestHeaders.Add("X-ModVault-Key", srv.LaunchUrl.Split("#key=")[1]);
        return http;
    }

    [Fact]
    public async Task WithoutTheKey_TheApiRefusesEverything()
    {
        var (db, _, srv) = StartServer();
        using var _1 = db;
        using var _2 = srv;
        using var stranger = new HttpClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync($"{srv.BaseUrl}/api/state")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.PostAsync($"{srv.BaseUrl}/api/seed-sample", null)).StatusCode);
        var page = await stranger.GetAsync(srv.BaseUrl + "/");
        Assert.False(page.Headers.Contains("Set-Cookie"));
        stranger.DefaultRequestHeaders.Add("X-ModVault-Key", "0000");
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync($"{srv.BaseUrl}/api/state")).StatusCode);
        Assert.Empty(db.ListGames());
        Assert.DoesNotContain(srv.LaunchUrl.Split('=')[1], await stranger.GetStringAsync(srv.BaseUrl + "/"));
    }

    private static ByteArrayContent Zip(params (string Name, string Text)[] files)
    {
        using var ms = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
            foreach (var (name, text) in files)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open());
                w.Write(text);
            }
        var content = new ByteArrayContent(ms.ToArray());
        content.Headers.ContentType = new("application/zip");
        return content;
    }

    [Fact]
    public async Task ARealGame_CanBeAddedModdedAndRestoredThroughTheApi()
    {
        var (db, _, srv) = StartServer();
        using var _1 = db;
        using var _2 = srv;
        using var http = SignedIn(srv);
        var folder = Path.Combine(_root, "Oyun Şövalye");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "hud.xml"), "VANILLA");

        var added = await http.PostAsync($"{srv.BaseUrl}/api/games",
            new StringContent(JsonSerializer.Serialize(new { name = "Şövalye", gameDataDir = folder }), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var id = JsonDocument.Parse(await added.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString();

        var url = $"{srv.BaseUrl}/api/games/{id}/mods?name={Uri.EscapeDataString("Işık Paketi")}&version=1.2.0";
        var imported = await http.PostAsync(url, Zip(("hud.xml", "MOD"), ("ışık.txt", "Ğ")));
        Assert.Equal(HttpStatusCode.Created, imported.StatusCode);
        Assert.Equal("Işık Paketi", db.ListMods(id!).Single().Name);
        Assert.Contains("nameUsed", await (await http.PostAsync(url, Zip(("a", "b")))).Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync($"{srv.BaseUrl}/api/games/{id}/deploy", null)).StatusCode);
        Assert.Equal("MOD", File.ReadAllText(Path.Combine(folder, "hud.xml")));
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync($"{srv.BaseUrl}/api/games/{id}/rollback", null)).StatusCode);
        Assert.Equal("VANILLA", File.ReadAllText(Path.Combine(folder, "hud.xml")));
        Assert.Equal(HttpStatusCode.OK, (await http.DeleteAsync($"{srv.BaseUrl}/api/games/{id}")).StatusCode);
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "vault", "incoming")));
    }

    [Fact]
    public async Task ABrokenArchive_IsRefusedWithACode()
    {
        var (db, engine, srv) = StartServer();
        using var _1 = db;
        using var _2 = srv;
        using var http = SignedIn(srv);
        var folder = Directory.CreateDirectory(Path.Combine(_root, "g")).FullName;
        var id = engine.AddGame("G", folder).Id;
        var bad = new ByteArrayContent("not a zip"u8.ToArray());
        bad.Headers.ContentType = new("application/zip");
        var res = await http.PostAsync($"{srv.BaseUrl}/api/games/{id}/mods?name=Bad", bad);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("archiveInvalid", await res.Content.ReadAsStringAsync());
        Assert.Empty(Directory.GetDirectories(Path.Combine(_root, "vault", "staging")));
    }

    [Fact]
    public void EveryTextTheProgramUses_Exists()
    {
        var en = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(_webRoot, "locales", "en.json")))!;
        var js = File.ReadAllText(Path.Combine(_webRoot, "app.js"));
        var used = System.Text.RegularExpressions.Regex.Matches(js + File.ReadAllText(Path.Combine(_webRoot, "index.html")), @"\bt\('(\w+)'|data-i18n=""(\w+)""")
            .Select(m => m.Groups[1].Value + m.Groups[2].Value).Distinct();
        Assert.All(used, k => Assert.Contains(k, en.Keys));
    }
}
