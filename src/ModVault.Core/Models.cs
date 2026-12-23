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
    string LoadAfter,
    string StagingDir,
    string ArchiveSha256,
    int FileCount,
    string ImportedUtc);

public sealed record ModFileRecord(
    string ModId,
    string RelativePath,
    long FileSize,
    string Sha256);

public sealed record FileOverride(
    string GameId,
    string RelativePath,
    string WinningModId,
    string UpdatedUtc);

public sealed record FileConflict(
    string RelativePath,
    string WinningModId,
    string WinningModName,
    bool IsOverridden,
    IReadOnlyList<CompetingMod> CompetingMods);

public sealed record CompetingMod(
    string ModId,
    string ModName,
    string Version,
    int LoadOrder);

public sealed record DependencyWarning(
    string ModName,
    string Severity, // "Error" | "Warning"
    string Code,     // "MissingDependency" | "VersionMismatch" | "IncompatibleMod" | "DependencyCycle"
    string Message,
    string Target = "",
    string Range = "",
    string Found = "");

public sealed record TopologicalSortResult(
    bool Succeeded,
    bool HasCycle,
    IReadOnlyList<string> CyclePath,
    IReadOnlyList<string> OrderedModIds,
    IReadOnlyList<DependencyWarning> Warnings);

public sealed record DiffLine(
    int? LeftLineNo,
    string? LeftText,
    int? RightLineNo,
    string? RightText,
    string Kind); // "Unchanged" | "Added" | "Removed" | "Changed"

public sealed record SideBySideDiff(
    string RelativePath,
    string LeftLabel,
    string RightLabel,
    bool IsBinary,
    int AddedCount,
    int RemovedCount,
    int ChangedCount,
    IReadOnlyList<DiffLine> Lines,
    bool IsTruncated = false);

public sealed record DeploymentPlan(
    string GameId,
    int ActiveModCount,
    int FilesToDeploy,
    int VanillaFilesToBackup,
    int OverriddenConflictCount,
    bool HasCycle,
    IReadOnlyList<string> CyclePath,
    IReadOnlyList<string> ExternalDriftPaths,
    IReadOnlyList<FileConflict> Conflicts,
    IReadOnlyList<DependencyWarning> Warnings);

public sealed record DeployResult(
    bool Succeeded,
    string TransactionId,
    string DeployMethod, // "Hardlink" | "Copy" | "Mixed"
    int FilesDeployed,
    int VanillaFilesBackedUp,
    int StaleFilesRemoved,
    int EditedFilesKept,
    bool RolledBackOnError,
    string Code,
    string Message);

public sealed record RollbackResult(
    bool Succeeded,
    int ModFilesRemoved,
    int VanillaFilesRestored,
    int EditedFilesKept,
    string Code,
    string Message);

public sealed record IntegrityAuditReport(
    string GameId,
    string AuditedUtc,
    int StagedChecked,
    int DeployedChecked,
    int VanillaChecked,
    IReadOnlyList<string> Issues,
    bool IsHealthy);

public sealed record DeployTransactionRecord(
    string Id,
    string GameId,
    string Kind,   // "Deploy" | "Rollback"
    string Status, // "InProgress" | "Committed" | "RolledBack"
    string StartedUtc,
    string FinishedUtc,
    int FilesDeployed,
    int FilesBackedUp,
    int FilesRemoved,
    string Summary);

/// <summary>One file change of a transaction. Without an undo path the file did not exist before.</summary>
public sealed record TxStep(string RelativePath, string? UndoPath, string NewSha256);

public sealed record MvPackImportResult(
    bool Succeeded,
    int ModsMatched,
    int OverridesApplied,
    IReadOnlyList<string> MissingMods,
    string Message);
