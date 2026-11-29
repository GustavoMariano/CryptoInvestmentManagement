[CmdletBinding()]
param(
    [string]$Dotnet = 'dotnet',
    [string]$InnoCompiler = 'ISCC.exe',
    [string]$OutputRoot = (Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts/release')
)

$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
[xml]$version = Get-Content -LiteralPath (Join-Path $repository 'Version.props')
$properties = $version.Project.PropertyGroup
$release = "$($properties.VersionPrefix)-$($properties.VersionSuffix)"
$baseName = "CIM-$release-Windows-x64"
$output = [IO.Directory]::CreateDirectory((Join-Path $OutputRoot $release)).FullName
$stage = [IO.Directory]::CreateTempSubdirectory('CIM-Release-').FullName
$publish = Join-Path $stage 'application'
$build = Join-Path $stage 'build'
$desktop = Join-Path $repository 'CryptoInvestmentManagement.Desktop/CryptoInvestmentManagement.Desktop.csproj'

& $Dotnet publish $desktop -c Release -r win-x64 --self-contained true --artifacts-path $build -o $publish `
    -p:PublishTrimmed=false -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false -p:NuGetAuditMode=all
if ($LASTEXITCODE -ne 0) { throw "Desktop publication failed. Staging is at $stage." }

$depsPath = Join-Path $publish 'CryptoInvestmentManagement.Desktop.deps.json'
$deps = Get-Content -LiteralPath $depsPath -Raw | ConvertFrom-Json -AsHashtable
foreach ($runtime in 'Microsoft.NETCore.App','Microsoft.WindowsDesktop.App') {
    if (!$deps.libraries.Contains("runtimepack.$runtime.Runtime.win-x64/$($properties.CimRuntimeVersion)")) {
        throw "Publish with a .NET 10 SDK that includes runtime $($properties.CimRuntimeVersion), as defined in Version.props."
    }
}
Get-ChildItem -LiteralPath $publish -Filter '*.pdb' -File -Recurse | ForEach-Object {
    Remove-Item -LiteralPath $_.FullName
}
$buildProducts = @(Get-ChildItem -LiteralPath $publish -File -Recurse)
if ($buildProducts | Where-Object {
    $_.Name -match '^CryptoInvestmentManagement\.UI\.|\.Tests\.|\.(db|db-wal|db-shm|pdb|ico|png|svg)$'
}) { throw 'Unexpected file in the self-contained application.' }

$assets = Get-ChildItem -LiteralPath (Join-Path $build 'obj/CryptoInvestmentManagement.Desktop') -Filter 'project.assets.json' -File -Recurse |
    Select-Object -First 1
& (Join-Path $PSScriptRoot 'Copy-ReleaseNotices.ps1') -PublishDirectory $publish -ProjectAssets $assets.FullName
$docs = [IO.Directory]::CreateDirectory((Join-Path $publish 'docs')).FullName
foreach ($file in 'USER-GUIDE.md','USER-GUIDE.pt-BR.md','RELEASE-NOTES.md','PRIVACY.md') {
    Copy-Item -LiteralPath (Join-Path $repository "docs/$file") -Destination $docs
}
Copy-Item -LiteralPath (Join-Path $repository 'docs/screenshots') -Destination $docs -Recurse
Copy-Item -LiteralPath (Join-Path $repository 'CHANGELOG.md') -Destination $publish

$installerStage = Join-Path $stage 'installer'
& (Join-Path $PSScriptRoot 'Build-Installer.ps1') -PublishDirectory $publish -OutputDirectory $installerStage -InnoCompiler $InnoCompiler
$zip = Join-Path $stage "$baseName.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($publish, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
$payload = Get-ChildItem -LiteralPath $publish -File -Recurse
$artifacts = @(
    Join-Path $installerStage "$baseName-Setup.exe"
    $zip
)
$checksums = foreach ($item in $artifacts) {
    $hash = Get-FileHash -LiteralPath $item -Algorithm SHA256
    "$($hash.Hash.ToLowerInvariant())  $([IO.Path]::GetFileName($item))"
}
Copy-Item -LiteralPath $artifacts -Destination $output -Force
$checksums | Set-Content -LiteralPath (Join-Path $output 'SHA256SUMS.txt') -Encoding ascii
[pscustomobject]@{
    Output = $output
    PublishDirectory = $publish
    PublishFiles = @($payload).Count
    PublishBytes = ($payload | Measure-Object Length -Sum).Sum
    Runtime = $properties.CimRuntimeVersion
}
