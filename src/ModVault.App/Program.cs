using System.Diagnostics;
using ModVault.Core;

namespace ModVault.App;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        int port = 43250;
        string vaultDir = Path.Combine(AppContext.BaseDirectory, "vault");
        bool openBrowser = true;
        bool selfCheck = false;
        bool seedSample = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out var p):
                    port = p; i++; break;
                case "--vault" when i + 1 < args.Length:
                    vaultDir = args[++i]; break;
                case "--no-browser":
                    openBrowser = false; break;
                case "--self-check":
                    selfCheck = true; openBrowser = false; port = 0; break;
                case "--seed-sample":
                    seedSample = true; break;
            }
        }

        Directory.CreateDirectory(vaultDir);
        var webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");

        using var db = new ModVaultDatabase(Path.Combine(vaultDir, "modvault.db"));
        var engine = new DeploymentEngine(db, vaultDir);
        if (seedSample) LocalWebServer.SeedSampleArmory(db, engine, vaultDir);

        using var server = new LocalWebServer(db, engine, vaultDir, webRoot, port);
        server.Start();
        Console.WriteLine($"ModVault running at {server.BaseUrl}");

        if (selfCheck)
        {
            using var http = new HttpClient();
            var resp = await http.GetAsync($"{server.BaseUrl}/api/state");
            resp.EnsureSuccessStatusCode();
            var body = await resp.Content.ReadAsStringAsync();
            if (!body.Contains("\"version\":\"1.0.0\""))
                throw new InvalidOperationException("Self-check payload mismatch.");
            Console.WriteLine("MODVAULT_SELF_CHECK_OK");
            return 0;
        }

        if (openBrowser)
        {
            try { Process.Start(new ProcessStartInfo(server.BaseUrl) { UseShellExecute = true }); }
            catch { }
        }

        var tcs = new TaskCompletionSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; tcs.TrySetResult(); };
        await tcs.Task;
        return 0;
    }
}
