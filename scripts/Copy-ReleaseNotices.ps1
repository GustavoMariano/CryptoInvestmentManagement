[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PublishDirectory,
    [Parameter(Mandatory)][string]$ProjectAssets
)

$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
$destination = [IO.Directory]::CreateDirectory((Join-Path $PublishDirectory 'licenses')).FullName
Get-ChildItem -LiteralPath (Join-Path $repository 'licenses') -File | Copy-Item -Destination $destination
Copy-Item -LiteralPath (Join-Path $repository 'THIRD-PARTY-NOTICES.txt') -Destination $PublishDirectory
$deps = Get-Content -LiteralPath (Join-Path $PublishDirectory 'CryptoInvestmentManagement.Desktop.deps.json') -Raw | ConvertFrom-Json -AsHashtable
$assets = Get-Content -LiteralPath $ProjectAssets -Raw | ConvertFrom-Json -AsHashtable
$inventory = foreach ($entry in $deps.libraries.GetEnumerator()) {
    if ($entry.Value.type -eq 'project') { continue }
    $package = $entry.Key -ireplace '^runtimepack\.', ''
    $packagePath = $assets.packageFolders.Keys | ForEach-Object {
        Join-Path $_ $package.ToLowerInvariant()
    } | Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
    if (!$packagePath) { throw "Could not locate restored dependency $package." }
    $spec = Get-ChildItem -LiteralPath $packagePath -Filter '*.nuspec' -File | Select-Object -First 1
    [xml]$manifest = Get-Content -LiteralPath $spec.FullName
    $metadata = $manifest.package.metadata
    $noticeFiles = @(Get-ChildItem -LiteralPath $packagePath -File -Recurse | Where-Object {
        $_.Name -match '^(licen[cs]e|notice|third[-_. ]*party[-_. ]*notice|copying|copyright)([-_. ].*)?$'
    })
    foreach ($notice in $noticeFiles) {
        $folder = Join-Path $destination $package
        $target = Join-Path $folder ([IO.Path]::GetRelativePath($packagePath, $notice.FullName))
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $target))
        Copy-Item -LiteralPath $notice.FullName -Destination $target
    }
    [pscustomobject]@{
        Package = $package
        License = $metadata.license.'#text'
        LicenseUrl = [string]$metadata.licenseUrl
        Repository = [string]$metadata.repository.url
        Commit = [string]$metadata.repository.commit
        IncludedNotices = @($noticeFiles | ForEach-Object { [IO.Path]::GetRelativePath($packagePath, $_.FullName) })
    }
}
$inventory | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $destination 'dependency-inventory.json') -Encoding utf8
