using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ModVault.Core;

public static class ProfilePackService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private sealed record PackModDto(
        string Name,
        string Version,
        bool Enabled,
        int LoadOrder,
        string RequiresMod,
        string ConflictsWith,
        string LoadAfter,
        string ArchiveSha256);

    private sealed record PackOverrideDto(string RelativePath, string WinningModName);

    private sealed record PackManifestDto(
        string Format,
        string GameName,
        string ProfileName,
        string ExportedUtc,
        string Note,
        List<PackModDto> Mods,
        List<PackOverrideDto> Overrides);

    /// <summary>
    /// Exports a portable, verifiable .mvpack ZIP containing manifest.json + SHA256SUMS.txt (zero copyrighted mod binaries).
    /// </summary>
    public static byte[] ExportMvPack(ModVaultDatabase db, string gameId)
    {
        var game = db.GetGame(gameId) ?? throw new KeyNotFoundException($"Game '{gameId}' not found.");
        var mods = db.ListMods(gameId);
        var modNamesById = mods.ToDictionary(m => m.Id, m => m.Name, StringComparer.Ordinal);
        var overrides = db.ListFileOverrides(gameId)
            .Where(o => modNamesById.ContainsKey(o.WinningModId))
            .Select(o => new PackOverrideDto(o.RelativePath, modNamesById[o.WinningModId]))
            .ToList();

        var manifest = new PackManifestDto(
            Format: "mvpack.v1",
            GameName: game.Name,
            ProfileName: game.ProfileName,
            ExportedUtc: DateTime.UtcNow.ToString("O"),
            Note: "Manifest-only profile pack — contains zero copyrighted mod binaries.",
            Mods: mods.Select(m => new PackModDto(
                m.Name, m.Version, m.Enabled, m.LoadOrder, m.RequiresMod, m.ConflictsWith, m.LoadAfter, m.ArchiveSha256)).ToList(),
            Overrides: overrides);

        var manifestBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest, JsonOpts));
        var manifestSha = Convert.ToHexStringLower(SHA256.HashData(manifestBytes));
        var sumsBytes = Encoding.ASCII.GetBytes($"{manifestSha}  manifest.json\n");

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var me = zip.CreateEntry("manifest.json", CompressionLevel.Optimal);
            using (var s = me.Open()) s.Write(manifestBytes, 0, manifestBytes.Length);

            var se = zip.CreateEntry("SHA256SUMS.txt", CompressionLevel.Optimal);
            using (var s = se.Open()) s.Write(sumsBytes, 0, sumsBytes.Length);
        }
        return ms.ToArray();
    }

    private const int MaxManifestBytes = 16 * 1024 * 1024;

    private static ZipArchive Open(byte[] bytes)
    {
        try { return new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read); }
        catch (InvalidDataException) { throw VaultError.Data("packInvalid", "This is not a .mvpack file."); }
    }

    /// <summary>A small archive can unpack to gigabytes, so the unpacked size is limited too.</summary>
    private static byte[] ReadLimited(Stream stream, int limit)
    {
        using var copy = new MemoryStream();
        var buffer = new byte[65536];
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            if (copy.Length + read > limit) throw VaultError.Data("packInvalid", "The .mvpack content is too large.");
            copy.Write(buffer, 0, read);
        }
        return copy.ToArray();
    }

    /// <summary>
    /// Verifies and imports a .mvpack ZIP archive, applying load order, enabled state, dependency rules, and per-file conflict overrides.
    /// </summary>
    public static MvPackImportResult ImportMvPack(ModVaultDatabase db, string gameId, byte[] packBytes)
    {
        _ = db.GetGame(gameId) ?? throw new KeyNotFoundException($"Game '{gameId}' not found.");
        if (packBytes.Length == 0 || packBytes.Length > 5 * 1024 * 1024)
            throw VaultError.Data("packInvalid", "Invalid .mvpack size.");

        byte[]? manifestBytes = null;
        string? expectedSha = null;

        using (var zip = Open(packBytes))
        {
            if (zip.Entries.Count > 16)
                throw VaultError.Data("packInvalid", "Unexpected entry count in .mvpack archive.");

            foreach (var entry in zip.Entries)
            {
                if (entry.FullName.Contains("..") || Path.IsPathRooted(entry.FullName))
                    throw VaultError.Data("packInvalid", $"Unsafe path in .mvpack: {entry.FullName}");

                if (string.Equals(entry.FullName, "manifest.json", StringComparison.OrdinalIgnoreCase))
                {
                    using var s = entry.Open();
                    manifestBytes = ReadLimited(s, MaxManifestBytes);
                }
                else if (string.Equals(entry.FullName, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    using var s = entry.Open();
                    var line = Encoding.ASCII.GetString(ReadLimited(s, 4096)).Split('\n')[0].Trim();
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 1) expectedSha = parts[0].ToLowerInvariant();
                }
            }
        }

        if (manifestBytes is null || string.IsNullOrWhiteSpace(expectedSha))
            throw VaultError.Data("packInvalid", ".mvpack must contain both manifest.json and SHA256SUMS.txt.");

        var actualSha = Convert.ToHexStringLower(SHA256.HashData(manifestBytes));
        if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
            throw VaultError.Data("packInvalid", $"Integrity mismatch in .mvpack: expected {expectedSha}, computed {actualSha}.");

        PackManifestDto? parsed;
        try { parsed = JsonSerializer.Deserialize<PackManifestDto>(manifestBytes, JsonOpts); }
        catch (JsonException) { throw VaultError.Data("packInvalid", "The .mvpack manifest is not valid JSON."); }
        var manifest = parsed ?? throw VaultError.Data("packInvalid", "Could not parse manifest.json.");
        if (!string.Equals(manifest.Format, "mvpack.v1", StringComparison.OrdinalIgnoreCase))
            throw VaultError.Data("packInvalid", $"Unsupported .mvpack format: {manifest.Format}");

        var existingMods = db.ListMods(gameId).ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
        var missing = new List<string>();
        var settings = new List<(string ModId, bool Enabled, string Requires, string Conflicts, string After)>();
        foreach (var pm in (manifest.Mods ?? []).OrderBy(m => m.LoadOrder))
        {
            if (string.IsNullOrWhiteSpace(pm.Name)) throw VaultError.Data("packInvalid", "The .mvpack lists a mod without a name.");
            if (!existingMods.Remove(pm.Name, out var local)) { missing.Add($"{pm.Name} v{pm.Version}"); continue; }
            settings.Add((local.Id, pm.Enabled, pm.RequiresMod ?? "", pm.ConflictsWith ?? "", pm.LoadAfter ?? ""));
        }

        var filesByMod = db.ListMods(gameId).ToDictionary(m => m.Name, m => (m.Id, Files: db.GetModFiles(m.Id).Select(f => f.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase);
        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ov in manifest.Overrides ?? [])
            if (ov.WinningModName is not null && ov.RelativePath is not null
                && filesByMod.TryGetValue(ov.WinningModName, out var winner) && winner.Files.TryGetValue(ov.RelativePath, out var known))
                overrides[known] = winner.Id;

        db.ApplyProfile(gameId, settings, overrides.Select(o => (o.Key, o.Value)).ToList());
        int matched = settings.Count, overridesApplied = overrides.Count;

        return new MvPackImportResult(
            Succeeded: true,
            ModsMatched: matched,
            OverridesApplied: overridesApplied,
            MissingMods: missing,
            Message: $"Imported .mvpack: {matched} mod(s) updated, {overridesApplied} override(s) applied, {missing.Count} missing.");
    }
}
