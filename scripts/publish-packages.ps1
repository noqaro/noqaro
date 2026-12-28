param(
    [string]$Configuration = "Release",
    [string]$OutputDir = "artifacts/nuget",
    [string]$Source = "https://nuget.cnb.cool/noqaro/nuget/-/packages/v3/index.json",
    [string]$VersionSuffix = "",
    [switch]$Push
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$outPath = Join-Path $repoRoot $OutputDir

if (Test-Path $outPath) {
    Remove-Item -Path $outPath -Recurse -Force
}
New-Item -ItemType Directory -Path $outPath -Force | Out-Null

$sdkProject = Join-Path $repoRoot "src/Noqaro.Sdk/Noqaro.Sdk.csproj"
Write-Host "Packing Noqaro.Sdk ..." -ForegroundColor Cyan
$packArgs = @("pack", $sdkProject, "-c", $Configuration, "-o", $outPath, "--nologo")
if (-not [string]::IsNullOrWhiteSpace($VersionSuffix)) {
    $packArgs += @("--version-suffix", $VersionSuffix)
}
& dotnet @packArgs
if ($LASTEXITCODE -ne 0) {
    throw "dotnet pack failed for Noqaro.Sdk"
}

Write-Host "`nPacked package in $outPath :" -ForegroundColor Green
Get-ChildItem -Path $outPath -File -Filter "*.nupkg" |
    Sort-Object Name |
    Select-Object Name, @{Name="SizeKB";Expression={[math]::Round($_.Length / 1KB, 1)}} |
    Format-Table -AutoSize

if ($Push) {
    $token = $env:REGISTRIES_NOQARO_NUGET
    if ([string]::IsNullOrWhiteSpace($token)) {
        throw "Environment variable REGISTRIES_NOQARO_NUGET is required to push to '$Source'."
    }

    $tempSourceName = "noqaro-cnb-push"
    $tempConfig = Join-Path ([System.IO.Path]::GetTempPath()) "noqaro-nuget-push-$([System.Guid]::NewGuid().ToString('N')).config"
    try {
        @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
  </packageSources>
</configuration>
"@ | Set-Content -Path $tempConfig -Encoding UTF8

        dotnet nuget add source $Source `
            --name $tempSourceName `
            --username cnb `
            --password $token `
            --store-password-in-clear-text `
            --configfile $tempConfig | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to configure temporary NuGet source '$Source'."
        }

        $nupkgs = Get-ChildItem -Path $outPath -Filter "*.nupkg" | Sort-Object Name
        foreach ($pkg in $nupkgs) {
            Write-Host "Pushing $($pkg.Name) to $Source ..." -ForegroundColor Cyan
            dotnet nuget push $pkg.FullName `
                --source $tempSourceName `
                --api-key $token `
                --configfile $tempConfig `
                --skip-duplicate
            if ($LASTEXITCODE -ne 0) {
                throw "dotnet nuget push failed for $($pkg.Name)"
            }
        }
        Write-Host "`nPackage pushed to '$Source'." -ForegroundColor Green
    }
    finally {
        if (Test-Path $tempConfig) {
            Remove-Item -Path $tempConfig -Force
        }
    }
}
