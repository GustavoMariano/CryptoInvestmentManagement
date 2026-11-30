[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PublishDirectory,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$InnoCompiler = 'ISCC.exe'
)

$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
$publish = (Resolve-Path -LiteralPath $PublishDirectory).Path
$output = [IO.Directory]::CreateDirectory($OutputDirectory).FullName
$compiler = (Get-Command $InnoCompiler -CommandType Application).Source
[xml]$version = Get-Content -LiteralPath (Join-Path $repository 'Version.props')
$properties = $version.Project.PropertyGroup
$release = "$($properties.VersionPrefix)-$($properties.VersionSuffix)"
$baseName = "CIM-$release-Windows-x64"
$executable = Join-Path $publish 'CryptoInvestmentManagement.Desktop.exe'
$fileVersion = (Get-Item -LiteralPath $executable).VersionInfo
if ($fileVersion.ProductVersion -ne $release -or $fileVersion.ProductName -ne $properties.Product -or
    $fileVersion.CompanyName -ne $properties.Authors) {
    throw 'The Desktop executable does not match Version.props.'
}

$arguments = @(
    "/DReleaseVersion=$release"
    "/DProductName=$($properties.Product)"
    "/DPublisher=$($properties.Authors)"
    "/DFileVersion=$($fileVersion.FileVersion)"
    "/DPublishPath=$publish"
    "/DOutputPath=$output"
    (Join-Path $repository 'installer/CIM.iss')
)
& $compiler @arguments
if ($LASTEXITCODE -ne 0) { throw "Inno Setup exited with code $LASTEXITCODE." }
Get-Item -LiteralPath (Join-Path $output "$baseName-Setup.exe")
