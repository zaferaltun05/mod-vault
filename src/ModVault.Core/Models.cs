namespace ModVault.Core;

public sealed record GameEntry(
    string Id,
    string Name,
    string GameDataDir,
    string ProfileName,
    string CreatedUtc);

public sealed record ModEntry(
    string Id,
    string GameId,
    string Name,
    string Version,
    string Category,
    bool Enabled,
    int LoadOrder,
    string RequiresMod,
    string ConflictsWith,
    string StagingDir,
    string ArchiveSha256,
    int FileCount,
    string ImportedUtc);

public sealed record ModFileRecord(
    string ModId,
    string RelativePath,
    long FileSize,
    string Sha256);

public sealed record FileConflict(
    string RelativePath,
    string WinningModId,
    string WinningModName,
    IReadOnlyList<string> CompetingModNames);

public sealed record DependencyWarning(
    string ModName,
    string Severity, // "Error" | "Warning"
    string Message);

public sealed record DeploymentPlan(
    string GameId,
    int ActiveModCount,
    int FilesToDeploy,
    int VanillaFilesToBackup,
    IReadOnlyList<FileConflict> Conflicts,
    IReadOnlyList<DependencyWarning> Warnings);

public sealed record DeployResult(
    bool Succeeded,
    int FilesDeployed,
    int VanillaFilesBackedUp,
    int StaleFilesRemoved,
    string Message);

public sealed record RollbackResult(
    bool Succeeded,
    int ModFilesRemoved,
    int VanillaFilesRestored,
    string Message);
