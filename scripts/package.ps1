param(
    [string]$Version = "1.0.0",
    [switch]$SmokeTest
)

$ErrorActionPreference = "Stop"
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$ReleaseDir = Join-Path $RepoRoot "releases\v$Version"
$StageDir = Join-Path $env:TEMP ("modvault-pkg-" + [guid]::NewGuid().ToString("N"))
$ZipPath = Join-Path $ReleaseDir "ModVault-v$Version-win-x64-portable.zip"
$SumsPath = Join-Path $ReleaseDir "SHA256SUMS.txt"

New-Item -ItemType Directory -Force -Path $ReleaseDir | Out-Null
New-Item -ItemType Directory -Force -Path $StageDir | Out-Null

try {
    dotnet publish (Join-Path $RepoRoot "src\ModVault.App\ModVault.App.csproj") `
        -c Release `
        -o $StageDir `
        --no-restore `
        -v minimal
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

    foreach ($doc in @("README.md", "README.tr.md", "LICENSE", "THIRD_PARTY_NOTICES.md")) {
        Copy-Item (Join-Path $RepoRoot $doc) (Join-Path $StageDir $doc) -Force
    }

    if (Test-Path $ZipPath) { Remove-Item $ZipPath -Force }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory($StageDir, $ZipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)

    $hash = (Get-FileHash -Path $ZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $(Split-Path $ZipPath -Leaf)" | Set-Content -Path $SumsPath -Encoding Ascii

    $sizeKb = [math]::Round((Get-Item $ZipPath).Length / 1KB, 1)
    Write-Output "PACKAGED: $ZipPath ($sizeKb KB)"
    Write-Output "SHA256: $hash"

    if ($SmokeTest) {
        $SmokeDir = Join-Path $env:TEMP ("modvault-smoke-" + [guid]::NewGuid().ToString("N"))
        try {
            [System.IO.Compression.ZipFile]::ExtractToDirectory($ZipPath, $SmokeDir)
            $exe = Join-Path $SmokeDir "ModVault.exe"
            if (-not (Test-Path $exe)) { throw "ModVault.exe missing from zip." }
            $outText = (& $exe --self-check --vault (Join-Path $SmokeDir "smoke-vault") 2>&1 | Out-String)
            if ($LASTEXITCODE -ne 0 -or ($outText -notmatch "MODVAULT_SELF_CHECK_OK")) {
                throw "Smoke self-check failed: $outText"
            }
            Write-Output "SMOKE PASS: unpacked into empty dir and verified /api/state"
        } finally {
            if (Test-Path $SmokeDir) { Remove-Item $SmokeDir -Recurse -Force -ErrorAction SilentlyContinue }
        }
    }
} finally {
    if (Test-Path $StageDir) { Remove-Item $StageDir -Recurse -Force -ErrorAction SilentlyContinue }
}
