$ErrorActionPreference = "Stop"
$localDotnet = Join-Path $env:USERPROFILE ".dotnet\dotnet.exe"
$dotnet = if (Test-Path $localDotnet) { $localDotnet } else { "dotnet" }

Write-Host "Using dotnet: $dotnet"
& $dotnet build "$PSScriptRoot\Mixwell.sln" -c Release
if ($LASTEXITCODE -ne 0) {
    Write-Host "Build failed with exit code $LASTEXITCODE; nothing was deployed."
    exit $LASTEXITCODE
}

if (Test-Path "C:\gla") {
    $outDir = Join-Path $PSScriptRoot "Mixwell\bin\Release\net10.0-windows"
    $dest = "C:\gla\Mixwell"
    $legacyNames = @("ModAtlas.dll", "ModAtlas.pdb", "ModAtlas.deps.json", "ModAtlas.json")

    # Remove stale ModAtlas.* artifacts an older build may have left in the output folder,
    # so they are never copied into the new Mixwell deployment directory.
    foreach ($legacyName in $legacyNames) {
        $legacyPath = Join-Path $outDir $legacyName
        if (Test-Path -LiteralPath $legacyPath) {
            Remove-Item -LiteralPath $legacyPath -Force
        }
    }

    # Rebuild the deployment directory from scratch, so files left over from older builds
    # (including legacy ModAtlas.dll / ModAtlas.json / ModAtlas.pdb / ModAtlas.deps.json) never linger.
    if (Test-Path -LiteralPath $dest) {
        Remove-Item -LiteralPath $dest -Recurse -Force
    }
    New-Item -ItemType Directory -Force -Path $dest | Out-Null

    # -Recurse is required: images\icon.png (and any future subdirectory) must be deployed as well.
    Copy-Item -Path (Join-Path $outDir "*") -Destination $dest -Recurse -Force

    # Belt-and-braces: make sure no legacy ModAtlas.* artifact exists in the deployment directory.
    foreach ($legacyName in $legacyNames) {
        $legacyPath = Join-Path $dest $legacyName
        if (Test-Path -LiteralPath $legacyPath) {
            Remove-Item -LiteralPath $legacyPath -Force
        }
    }

    foreach ($required in @("Mixwell.dll", "Mixwell.json", "images\icon.png")) {
        if (-not (Test-Path -LiteralPath (Join-Path $dest $required))) {
            throw "Deploy failed: missing $dest\$required"
        }
    }
    Write-Host "Deployed to $dest"
}
