using System.Diagnostics;
using System.Net;
using ModVault.Core;

namespace ModVault.App;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var port = 43250;
        var vaultDir = Path.Combine(AppContext.BaseDirectory, "vault");
        bool openBrowser = true, selfCheck = false, seedSample = false;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out var p) && p is > 0 and < 65536: port = p; i++; break;
                case "--vault" when i + 1 < args.Length: vaultDir = args[++i]; break;
                case "--no-browser": openBrowser = false; break;
                case "--seed-sample": seedSample = true; break;
                case "--self-check": selfCheck = true; break;
                case "--version": Console.WriteLine($"ModVault {LocalWebServer.Version}"); return 0;
                default:
                    Console.Error.WriteLine($"Unknown or incomplete option: {args[i]}");
                    Console.Error.WriteLine("Usage: ModVault [--port N] [--vault FOLDER] [--no-browser] [--seed-sample] [--self-check] [--version]");
                    return 1;
            }
        }

        if (selfCheck) return await SelfCheckAsync();

        FileStream vaultLock;
        try
        {
            Directory.CreateDirectory(vaultDir);
            // Two instances on one vault could undo each other's work.
            vaultLock = new FileStream(Path.Combine(vaultDir, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"The vault folder cannot be used: {Path.GetFullPath(vaultDir)}");
            Console.Error.WriteLine("ModVault may already be running, or the folder may be read-only. Use --vault to choose another folder.");
            return 2;
        }

        using (vaultLock)
        {
            using var db = new ModVaultDatabase(Path.Combine(vaultDir, "modvault.db"));
            var engine = new DeploymentEngine(db, vaultDir);
            if (engine.RecoveredAtStart > 0) Console.WriteLine($"Undid {engine.RecoveredAtStart} operation(s) that had been interrupted.");
            if (seedSample) LocalWebServer.SeedSampleArmory(db, engine, vaultDir);

            var webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            var server = new LocalWebServer(db, engine, vaultDir, webRoot, port);
            try { server.Start(); }
            catch (HttpListenerException)
            {
                server.Dispose();
                server = new LocalWebServer(db, engine, vaultDir, webRoot); // the port is taken: use a free one
                server.Start();
            }
            using (server)
            {
                Console.WriteLine($"ModVault {LocalWebServer.Version} is running. Open this address in a browser; do not share it:");
                Console.WriteLine(server.LaunchUrl);
                Console.WriteLine("Close this window or press Ctrl+C to stop it.");
                if (openBrowser)
                {
                    try { Process.Start(new ProcessStartInfo(server.LaunchUrl) { UseShellExecute = true }); }
                    catch (System.ComponentModel.Win32Exception) { Console.WriteLine("Open the address above in a browser."); }
                }
                var stop = new TaskCompletionSource();
                Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.TrySetResult(); };
                await stop.Task;
            }
        }
        return 0;
    }

    /// <summary>Uses the whole program once in a temporary folder: page, sample mods, deployment and rollback.</summary>
    private static async Task<int> SelfCheckAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"modvault-check-{Guid.NewGuid():N}");
        try
        {
            using var db = new ModVaultDatabase(Path.Combine(dir, "modvault.db"));
            var engine = new DeploymentEngine(db, dir);
            using var server = new LocalWebServer(db, engine, dir, Path.Combine(AppContext.BaseDirectory, "wwwroot"));
            server.Start();
            using var http = new HttpClient();
            http.DefaultRequestHeaders.Add("X-ModVault-Key", server.LaunchUrl.Split("#key=")[1]);
            if (!(await http.GetStringAsync(server.LaunchUrl)).Contains("app.js")) throw new InvalidOperationException("The page is missing.");
            await http.GetStringAsync(server.BaseUrl + "/api/state"); // refused without the key

            var hud = Path.Combine(dir, "sample-game", "Data", "ui", "hud.xml");
            LocalWebServer.SeedSampleArmory(db, engine, dir);
            var game = db.ListGames().Single();
            if (!File.ReadAllText(hud).Contains("dark-armory")) throw new InvalidOperationException("The deployment did not arrive.");
            if (!engine.AuditIntegrity(game.Id).IsHealthy) throw new InvalidOperationException("The audit found issues.");
            if (!engine.RollbackToVanilla(game.Id).Succeeded || !File.ReadAllText(hud).Contains("vanilla")) throw new InvalidOperationException("The rollback did not restore the original.");
            Console.WriteLine($"MODVAULT_SELF_CHECK_OK {LocalWebServer.Version}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Self-check failed: {ex.Message}");
            return 3;
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }
}
