using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using ModVault.Core;

namespace ModVault.App;

public sealed class LocalWebServer : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public static readonly string Version = typeof(LocalWebServer).Assembly.GetName().Version!.ToString(3);
    private const long MaxUploadBytes = 2L * 1024 * 1024 * 1024;

    private readonly ModVaultDatabase _db;
    private readonly DeploymentEngine _engine;
    private readonly string _vaultRoot;
    private readonly string _webRoot;
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();

    public int Port { get; }
    // Without this key, other accounts and programs on the computer could change files through the server.
    private readonly string _key = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    /// <summary>
    /// The address for the person who started ModVault. The part after # never leaves the browser; the page sends it as a
    /// header. A cookie would not do: browsers send cookies to every port of 127.0.0.1, also to servers of other people.
    /// </summary>
    public string LaunchUrl => $"{BaseUrl}/#key={_key}";

    public string BaseUrl => $"http://127.0.0.1:{Port}";

    public LocalWebServer(ModVaultDatabase db, DeploymentEngine engine, string vaultRoot, string webRoot, int port = 0)
    {
        _db = db;
        _engine = engine;
        _vaultRoot = Path.GetFullPath(vaultRoot);
        _webRoot = Path.GetFullPath(webRoot);
        Port = port == 0 ? PickFreePort() : port;
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
    }

    public void Start()
    {
        _listener.Start();
        _ = Task.Run(() => ServeLoopAsync(_cts.Token));
    }

    private async Task ServeLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync().WaitAsync(ct); }
            catch { break; }
            _ = Task.Run(() => HandleAsync(ctx), ct);
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        res.Headers["X-Content-Type-Options"] = "nosniff";
        res.Headers["Referrer-Policy"] = "no-referrer";
        res.Headers["Cache-Control"] = "no-store";
        res.Headers["X-Frame-Options"] = "DENY";
        res.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";

        try
        {
            if (!IsAllowedHost(req.UserHostName))
            {
                if (req.HttpMethod == "HEAD") { res.StatusCode = 403; res.Close(); return; }
                await WriteJsonAsync(res, 403, new { error = "Forbidden host header." });
                return;
            }

            var path = req.Url?.AbsolutePath ?? "/";
            var method = req.HttpMethod.ToUpperInvariant();

            // The answer to HEAD has no body; writing one would fail and leave the browser waiting.
            if (method == "HEAD")
            {
                if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)) res.StatusCode = 405;
                else
                {
                    try { if (!File.Exists(StaticPath(path))) res.StatusCode = 404; }
                    catch (InvalidDataException) { res.StatusCode = 400; }
                }
                res.Close();
                return;
            }

            if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsKey(req.Headers["X-ModVault-Key"]))
                {
                    await WriteJsonAsync(res, 401, new { error = "Open ModVault with the address shown in its window.", code = "session" });
                    return;
                }
                if (method is "POST" or "PUT" or "PATCH" or "DELETE")
                {
                    var origin = req.Headers["Origin"];
                    if (!string.IsNullOrEmpty(origin) && !IsAllowedOrigin(origin))
                    {
                        await WriteJsonAsync(res, 403, new { error = "Forbidden cross-origin request." });
                        return;
                    }
                    // Archives are streamed to disk; a cross-site page cannot send this type without permission.
                    var upload = method == "POST" && path.EndsWith("/mods", StringComparison.Ordinal);
                    if (req.ContentLength64 > (upload ? MaxUploadBytes : 8 * 1024 * 1024))
                    {
                        await WriteJsonAsync(res, 413, new { error = "Payload too large.", code = "archiveTooLarge" });
                        return;
                    }
                    if (req.HasEntityBody && !(req.ContentType ?? "").StartsWith(upload ? "application/zip" : "application/json", StringComparison.OrdinalIgnoreCase))
                    {
                        await WriteJsonAsync(res, 415, new { error = "Unexpected Content-Type." });
                        return;
                    }
                }
                await HandleApiAsync(req, res, method, path);
                return;
            }

            await ServeStaticAsync(res, path);
        }
        catch (JsonException) { await TryWriteErrorAsync(res, 400, new InvalidDataException("Invalid JSON body.")); }
        catch (Exception ex)
        {
            await TryWriteErrorAsync(res, ex switch
            {
                KeyNotFoundException or FileNotFoundException => 404,
                InvalidDataException or ArgumentException or FormatException => 400,
                IOException or UnauthorizedAccessException => 409,
                _ => 500
            }, ex);
        }
    }

    private static async Task TryWriteErrorAsync(HttpListenerResponse res, int status, Exception ex)
    {
        try { await WriteJsonAsync(res, status, new { error = ex.Message, code = ex.Data["code"] as string ?? "", detail = ex.Data["detail"] as string ?? "" }); }
        catch (Exception e) when (e is HttpListenerException or InvalidOperationException) { res.Abort(); } // the browser is gone or the answer has begun
    }

    private async Task HandleApiAsync(HttpListenerRequest req, HttpListenerResponse res, string method, string path)
    {
        if (method == "GET" && path == "/api/state")
        {
            var games = _db.ListGames();
            var details = games.Select(g => new
            {
                game = g,
                mods = _db.ListMods(g.Id),
                plan = _engine.BuildPlan(g.Id, checkDrift: false),
                overrides = _db.ListFileOverrides(g.Id),
                transactions = _db.ListTransactions(g.Id),
                vanillaBackupCount = _db.GetVanillaBackups(g.Id).Count,
                deployedCount = _db.GetDeploymentJournal(g.Id).Count
            }).ToList();

            await WriteJsonAsync(res, 200, new { version = Version, games = details });
            return;
        }

        if (method == "POST" && path == "/api/games")
        {
            var b = await ReadJsonAsync(req);
            var g = _engine.AddGame(GetStr(b, "name"), GetStr(b, "gameDataDir"), GetStr(b, "profileName", "Default"));
            await WriteJsonAsync(res, 201, g);
            return;
        }

        if (method == "POST" && path == "/api/seed-sample")
        {
            SeedSampleArmory(_db, _engine, _vaultRoot);
            await WriteJsonAsync(res, 201, new { seeded = true });
            return;
        }

        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 3 && parts[1] == "games" && method == "DELETE")
        {
            _engine.RemoveGame(parts[2]);
            await WriteJsonAsync(res, 200, new { deleted = true });
            return;
        }
        if (parts.Length == 4 && parts[1] == "games")
        {
            var gameId = parts[2];
            switch (parts[3])
            {
                case "mods" when method == "POST":
                    await WriteJsonAsync(res, 201, await ImportUploadAsync(req, gameId));
                    return;
                case "deploy" when method == "POST":
                    var dep = _engine.Deploy(gameId);
                    await WriteJsonAsync(res, dep.Succeeded ? 200 : 409, dep);
                    return;
                case "rollback" when method == "POST":
                    var rb = _engine.RollbackToVanilla(gameId);
                    await WriteJsonAsync(res, rb.Succeeded ? 200 : 409, rb);
                    return;
                case "autosort" when method == "POST":
                    var sort = _engine.AutoSortLoadOrder(gameId);
                    if (sort.Succeeded) await WriteJsonAsync(res, 200, sort);
                    else await WriteJsonAsync(res, 409, new { error = $"The rules form a circle: {string.Join(" -> ", sort.CyclePath)}.", code = "cycle", sort.CyclePath });
                    return;
                case "audit" when method == "POST":
                    await WriteJsonAsync(res, 200, _engine.AuditIntegrity(gameId));
                    return;
                case "overrides" when method == "POST":
                {
                    var b = await ReadJsonAsync(req);
                    var rel = GetStr(b, "relativePath");
                    var winId = GetStr(b, "winningModId");
                    if (string.IsNullOrWhiteSpace(rel)) throw new ArgumentException("relativePath is required.");
                    if (string.IsNullOrWhiteSpace(winId))
                        _db.ClearFileOverride(gameId, rel);
                    else
                        _db.SetFileOverride(gameId, rel, winId);
                    await WriteJsonAsync(res, 200, new { updated = true });
                    return;
                }
                case "diff" when method == "POST":
                {
                    var b = await ReadJsonAsync(req);
                    var diff = _engine.CompareConflictingFile(
                        gameId,
                        GetStr(b, "relativePath"),
                        GetStr(b, "leftModId"),
                        GetStr(b, "rightModId"));
                    await WriteJsonAsync(res, 200, diff);
                    return;
                }
                case "mvpack" when method == "GET":
                {
                    var bytes = ProfilePackService.ExportMvPack(_db, gameId);
                    res.StatusCode = 200;
                    res.ContentType = "application/zip";
                    res.Headers["Content-Disposition"] = $"attachment; filename=\"{gameId}.mvpack\"";
                    res.ContentLength64 = bytes.Length;
                    await res.OutputStream.WriteAsync(bytes);
                    res.Close();
                    return;
                }
                case "mvpack" when method == "POST":
                {
                    var b = await ReadJsonAsync(req);
                    var b64 = GetStr(b, "packBase64");
                    if (string.IsNullOrWhiteSpace(b64)) throw new ArgumentException("packBase64 is required.");
                    var raw = Convert.FromBase64String(b64);
                    var imp = ProfilePackService.ImportMvPack(_db, gameId, raw);
                    await WriteJsonAsync(res, 200, imp);
                    return;
                }
            }
        }

        if (parts.Length == 4 && parts[1] == "mods" && parts[3] == "toggle" && method == "POST")
        {
            var ok = _db.ToggleMod(parts[2]);
            await WriteJsonAsync(res, ok ? 200 : 404, new { toggled = ok });
            return;
        }
        if (parts.Length == 4 && parts[1] == "mods" && parts[3] == "rules" && method == "PUT")
        {
            var b = await ReadJsonAsync(req);
            var ok = _db.UpdateModRules(parts[2], GetStr(b, "requiresMod"), GetStr(b, "conflictsWith"), GetStr(b, "loadAfter"));
            await WriteJsonAsync(res, ok ? 200 : 404, new { updated = ok });
            return;
        }
        if (parts.Length == 4 && parts[1] == "mods" && parts[3] == "order" && method == "POST")
        {
            var b = await ReadJsonAsync(req);
            if (!b.TryGetProperty("loadOrder", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var order))
                throw new InvalidDataException("loadOrder must be a whole number.");
            var ok = _db.SetLoadOrder(parts[2], order);
            await WriteJsonAsync(res, ok ? 200 : 404, new { updated = ok });
            return;
        }
        if (parts.Length == 3 && parts[1] == "mods" && method == "DELETE")
        {
            var ok = _engine.DeleteMod(parts[2]);
            await WriteJsonAsync(res, ok ? 200 : 404, new { deleted = ok });
            return;
        }

        await WriteJsonAsync(res, 404, new { error = "Not found." });
    }

    private async Task<ModEntry> ImportUploadAsync(HttpListenerRequest req, string gameId)
    {
        // HttpListener reads the query with the system encoding, so it is decoded as UTF-8 here.
        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in (req.Url?.Query ?? "").TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var at = pair.IndexOf('=');
            if (at > 0) query[pair[..at]] = Uri.UnescapeDataString(pair[(at + 1)..].Replace('+', ' '));
        }
        string Q(string key) => query.GetValueOrDefault(key, "");

        _ = _db.GetGame(gameId) ?? throw VaultError.GameMissing(gameId);
        _db.RequireFreeModName(gameId, Q("name"));
        var incoming = Path.Combine(_vaultRoot, "incoming");
        Directory.CreateDirectory(incoming);
        var temp = Path.Combine(incoming, $"{Guid.NewGuid():N}.zip");
        try
        {
            await using (var file = File.Create(temp))
            {
                var buffer = new byte[128 * 1024];
                long total = 0;
                int read;
                while ((read = await req.InputStream.ReadAsync(buffer)) > 0)
                {
                    if ((total += read) > MaxUploadBytes) throw VaultError.Data("archiveTooLarge", "The archive is larger than 2 GB.");
                    await file.WriteAsync(buffer.AsMemory(0, read));
                }
            }
            try
            {
                return _engine.ImportModZip(gameId, Q("name"), Q("version"), temp, Q("category"), Q("requires"), Q("conflicts"), Q("after"), Q("strip") == "1");
            }
            catch (InvalidDataException ex) when (ex.Data["code"] is null)
            {
                throw VaultError.Data("archiveInvalid", "The file is not a readable ZIP archive.");
            }
        }
        finally { File.Delete(temp); }
    }

    public static void SeedSampleArmory(ModVaultDatabase db, DeploymentEngine engine, string vaultRoot) =>
        engine.Exclusively(() => CreateSample(db, engine, vaultRoot));

    private static void CreateSample(ModVaultDatabase db, DeploymentEngine engine, string vaultRoot)
    {
        if (db.ListGames().Count > 0) return;
        var sampleGameDir = Path.Combine(vaultRoot, "sample-game", "Data");
        Directory.CreateDirectory(Path.Combine(sampleGameDir, "config"));
        Directory.CreateDirectory(Path.Combine(sampleGameDir, "ui"));
        File.WriteAllText(Path.Combine(sampleGameDir, "config", "graphics.ini"), "[Display]\nResolution=1920x1080\nShadows=Medium\nBloom=true\n");
        File.WriteAllText(Path.Combine(sampleGameDir, "ui", "hud.xml"), "<hud theme=\"vanilla\">\n  <scale>1.0</scale>\n</hud>\n");

        var game = db.AddGame("Starrealm RPG (Sample)", sampleGameDir, "Graphics Overhaul");

        var zipsDir = Path.Combine(vaultRoot, "sample-archives");
        Directory.CreateDirectory(zipsDir);

        string MakeZip(string name, Dictionary<string, string> files)
        {
            var p = Path.Combine(zipsDir, name);
            if (File.Exists(p)) File.Delete(p);
            using var z = ZipFile.Open(p, ZipArchiveMode.Create);
            foreach (var (rel, content) in files)
            {
                var e = z.CreateEntry(rel);
                using var w = new StreamWriter(e.Open(), Encoding.UTF8);
                w.Write(content);
            }
            return p;
        }

        var z1 = MakeZip("CoreFramework_v1.4.zip", new()
        {
            ["scripts/core_lib.lua"] = "-- Core Framework v1.4.0\nreturn { api = 14 }\n"
        });
        var z2 = MakeZip("HDTextures_v2.0.zip", new()
        {
            ["config/graphics.ini"] = "[Display]\nResolution=2560x1440\nShadows=Ultra\nBloom=true\nAnisotropic=16x\n",
            ["ui/hud.xml"] = "<hud theme=\"hd-textures\">\n  <scale>1.15</scale>\n  <font>CrispSans</font>\n</hud>\n"
        });
        var z3 = MakeZip("DarkUI_v3.1.zip", new()
        {
            ["config/graphics.ini"] = "[Display]\nResolution=2560x1440\nShadows=High\nBloom=false\nNightGamma=1.12\n",
            ["ui/hud.xml"] = "<hud theme=\"dark-armory\">\n  <scale>1.05</scale>\n  <font>ArmoryMono</font>\n</hud>\n",
            ["ui/minimap.xml"] = "<minimap style=\"compact\"/>\n"
        });

        engine.ImportModZip(game.Id, "Core Framework", "1.4.0", z1, "Framework");
        engine.ImportModZip(game.Id, "HD Textures Pack", "2.0.0", z2, "Graphics", requiresMod: "Core Framework >=1.2.0");
        engine.ImportModZip(game.Id, "Dark UI Overhaul", "3.1.0", z3, "UI", requiresMod: "Core Framework ^1.0.0", loadAfter: "HD Textures Pack");
        engine.Deploy(game.Id);
    }

    private string StaticPath(string urlPath)
    {
        var decoded = Uri.UnescapeDataString(urlPath);
        return SafeZipExtractor.ResolveSafeChildPath(_webRoot, decoded == "/" ? "index.html" : decoded.TrimStart('/'));
    }

    private async Task ServeStaticAsync(HttpListenerResponse res, string urlPath)
    {
        var full = StaticPath(urlPath);
        if (!File.Exists(full))
        {
            await WriteJsonAsync(res, 404, new { error = "Not found." });
            return;
        }
        var ext = Path.GetExtension(full).ToLowerInvariant();
        res.ContentType = ext switch
        {
            ".html" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".js" => "application/javascript; charset=utf-8",
            ".json" => "application/json; charset=utf-8",
            ".svg" => "image/svg+xml",
            _ => "application/octet-stream"
        };
        var data = await File.ReadAllBytesAsync(full);
        res.StatusCode = 200;
        res.ContentLength64 = data.Length;
        await res.OutputStream.WriteAsync(data);
        res.Close();
    }

    private bool IsKey(string? value) => value is not null &&
        System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(value), Encoding.UTF8.GetBytes(_key));

    private bool IsAllowedHost(string? host) =>
        string.Equals(host, $"127.0.0.1:{Port}", StringComparison.Ordinal) || string.Equals(host, $"localhost:{Port}", StringComparison.OrdinalIgnoreCase);

    private bool IsAllowedOrigin(string origin) =>
        string.Equals(origin, $"http://127.0.0.1:{Port}", StringComparison.OrdinalIgnoreCase)
        || string.Equals(origin, $"http://localhost:{Port}", StringComparison.OrdinalIgnoreCase);

    private static async Task<JsonElement> ReadJsonAsync(HttpListenerRequest req)
    {
        if (!req.HasEntityBody) return JsonDocument.Parse("{}").RootElement;
        if (req.ContentLength64 < 0) throw new InvalidDataException("Content-Length is required.");
        using var r = new StreamReader(req.InputStream, Encoding.UTF8);
        var txt = await r.ReadToEndAsync();
        var root = JsonDocument.Parse(string.IsNullOrWhiteSpace(txt) ? "{}" : txt).RootElement;
        return root.ValueKind == JsonValueKind.Object ? root : throw new InvalidDataException("The body must be a JSON object.");
    }

    private static string GetStr(JsonElement el, string prop, string fallback = "")
    {
        if (!el.TryGetProperty(prop, out var v) || v.ValueKind != JsonValueKind.String) return fallback;
        try { return v.GetString() ?? fallback; }
        catch (InvalidOperationException) { throw new InvalidDataException($"{prop} is not a valid text."); } // half of a surrogate pair
    }

    private static async Task WriteJsonAsync(HttpListenerResponse res, int status, object payload)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOpts));
        res.StatusCode = status;
        res.ContentType = "application/json; charset=utf-8";
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes);
        res.Close();
    }

    private static int PickFreePort()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    public void Dispose()
    {
        _cts.Cancel();
        if (_listener.IsListening) _listener.Stop();
        _listener.Close();
        _cts.Dispose();
    }
}
