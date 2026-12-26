param(
    [switch]$SkipBuild,
    [string]$GitHubUser = ""
)

$ErrorActionPreference = "Stop"

if (-not $SkipBuild) {
    & "$PSScriptRoot\build.ps1"
    if ($LASTEXITCODE -ne 0) {
        throw "build.ps1 failed with exit code $LASTEXITCODE"
    }
}

$deployDir = "C:\gla\Mixwell"
$manifestPath = Join-Path $deployDir "Mixwell.json"
if (-not (Test-Path -LiteralPath $manifestPath)) {
    throw "Missing deployed manifest: $manifestPath"
}

$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$version = [string]$manifest.AssemblyVersion
if ([string]::IsNullOrWhiteSpace($version)) {
    throw "AssemblyVersion is empty in $manifestPath"
}

$distDir = Join-Path $PSScriptRoot "dist"
New-Item -ItemType Directory -Force -Path $distDir | Out-Null

$zipName = "Mixwell-v$version.zip"
$zipPath = Join-Path $distDir $zipName
if (Test-Path -LiteralPath $zipPath) {
    Remove-Item -LiteralPath $zipPath -Force
}

Compress-Archive -Path (Join-Path $deployDir "*") -DestinationPath $zipPath -CompressionLevel Optimal
Write-Host "Packaged release zip: $zipPath"

# Sync repo.json version, LastUpdate, and download links
$repoJsonPath = Join-Path $PSScriptRoot "repo.json"
if (Test-Path -LiteralPath $repoJsonPath) {
    $repoList = Get-Content -LiteralPath $repoJsonPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($repoList.Count -gt 0) {
        $entry = $repoList[0]
        $repoUrl = [string]$entry.RepoUrl
        if (-not [string]::IsNullOrWhiteSpace($GitHubUser)) {
            $repoUrl = "https://github.com/$GitHubUser/Mixwell"
            $entry.RepoUrl = $repoUrl
        }

        $tag = "v$version"
        $dlUrl = "$repoUrl/releases/download/$tag/$zipName"
        $entry.AssemblyVersion = $version
        $entry.LastUpdate = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
        $entry.DownloadLinkInstall = $dlUrl
        $entry.DownloadLinkUpdate = $dlUrl
        $entry.DownloadLinkTesting = $dlUrl

        $jsonOut = ConvertTo-Json -InputObject @($entry) -Depth 5
        [System.IO.File]::WriteAllText($repoJsonPath, $jsonOut + "`r`n", [System.Text.UTF8Encoding]::new($false))
        Write-Host "Updated repo.json -> $tag ($dlUrl)"
    }
}
