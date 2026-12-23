<#
.SYNOPSIS
  Builds the portable ZIP and SHA256SUMS.txt under releases\v<version>\ and, with -SmokeTest, unpacks and uses it.
  Everything temporary stays inside the releases folder.
#>
param([switch]$SmokeTest)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
$release = Join-Path $root "releases\v$version"
$stage = Join-Path $root "releases\stage-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
$name = "ModVault-v$version-win-x64-portable"
$zip = Join-Path $release "$name.zip"
New-Item -ItemType Directory -Force $release, $stage | Out-Null
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

try {
    # With the runtime inside, nothing has to be installed.
    dotnet publish (Join-Path $root 'src\ModVault.App\ModVault.App.csproj') -c Release -r win-x64 --self-contained true -p:DebugType=none -o (Join-Path $stage $name) -v quiet --nologo
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }
    foreach ($file in 'README.md', 'README.tr.md', 'LICENSE', 'CHANGELOG.md', 'CONTRIBUTING.md', 'SECURITY.md', 'THIRD_PARTY_NOTICES.md') { Copy-Item (Join-Path $root $file) (Join-Path $stage $name) }
    Copy-Item (Join-Path $root 'docs') (Join-Path $stage "$name\docs") -Recurse

    # Fixed order and time, so that the same files always give the same ZIP.
    if (Test-Path $zip) { Remove-Item $zip }
    $archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
    try {
        $files = [string[]](Get-ChildItem $stage -Recurse -File | ForEach-Object { $_.FullName.Substring($stage.Length + 1) })
        [Array]::Sort($files, [StringComparer]::Ordinal)
        foreach ($file in $files) {
            $entry = $archive.CreateEntry($file.Replace('\', '/'), 'Optimal')
            $entry.LastWriteTime = [DateTimeOffset]::new(1980, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
            $target = $entry.Open()
            $source = [IO.File]::OpenRead((Join-Path $stage $file))
            try { $source.CopyTo($target) } finally { $source.Dispose(); $target.Dispose() }
        }
    } finally { $archive.Dispose() }
    $hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText((Join-Path $release 'SHA256SUMS.txt'), "$hash  $name.zip`n")
    Write-Output ('{0}.zip  {1} files, {2:N1} MB' -f $name, $files.Count, ((Get-Item $zip).Length / 1MB))
    Write-Output "SHA-256 $hash"

    if ($SmokeTest) {
        $line = (Get-Content (Join-Path $release 'SHA256SUMS.txt') -Raw).Trim() -split '\s+'
        if ((Get-FileHash (Join-Path $release $line[1]) -Algorithm SHA256).Hash -ne $line[0]) { throw 'SHA256SUMS.txt does not belong to the ZIP.' }
        # A space and Turkish letters, as in many real paths. No .NET may be found from outside.
        $place = Join-Path $stage ("smoke " + [char]0x011E + [char]0x00FC + [char]0x015F)
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, $place)
        $env:DOTNET_ROOT = Join-Path $stage 'nothing'
        $env:DOTNET_MULTILEVEL_LOOKUP = '0'
        $answer = & (Join-Path $place "$name\ModVault.exe") --self-check
        if ($LASTEXITCODE -ne 0 -or "$answer" -ne "MODVAULT_SELF_CHECK_OK $version") { throw "The self-check failed: $answer" }
        Write-Output 'The unpacked package starts, applies the sample mods, restores the original files and shows the page.'
    }
} finally {
    Remove-Item $stage -Recurse -Force
}
