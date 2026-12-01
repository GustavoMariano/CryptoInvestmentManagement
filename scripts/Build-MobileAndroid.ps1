[CmdletBinding()]
param(
    [string]$Dotnet = $env:CIM_MOBILE_DOTNET,
    [string]$AndroidSdk = $env:ANDROID_HOME,
    [string]$JavaSdk = $env:JAVA_HOME,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [ValidateSet('build', 'publish')][string]$Action = 'publish',
    [switch]$Diagnostics,
    [string]$OutputRoot
)

$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'MobileAndroidTools.ps1')
$tools = Find-CimMobileTools -Dotnet $Dotnet -AndroidSdk $AndroidSdk -JavaSdk $JavaSdk -RequireBuild
$previousCliHome = $env:DOTNET_CLI_HOME
if (!$OutputRoot) { $OutputRoot = Join-Path $repository 'artifacts/mobile' }
$mode = if ($Diagnostics) { 'diagnostics' } else { 'app' }
$output = Join-Path ($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputRoot)) $mode
$diagnosticsProperty = if ($Diagnostics) { 'true' } else { 'false' }

Push-Location -LiteralPath (Join-Path $repository 'CryptoInvestmentManagement.Mobile')
try {
    if ($tools.CliHome) { $env:DOTNET_CLI_HOME = $tools.CliHome }
    $version = & $tools.Dotnet --version
    if ($LASTEXITCODE -ne 0 -or $version -notmatch '^11\.0\.1\d\d$') {
        throw 'Select a compatible .NET 11 SDK via -Dotnet or CIM_MOBILE_DOTNET and install its maui-android workload.'
    }

    $buildArguments = @('-f','net11.0-android','-c',$Configuration,'--artifacts-path',$output,'--tl:off',
        '-p:CimMobileTarget=android',"-p:CimMobileDiagnostics=$diagnosticsProperty",'-p:NuGetAuditMode=all',
        "-p:AndroidSdkDirectory=$($tools.AndroidSdk)","-p:JavaSdkDirectory=$($tools.JavaSdk)")
    & $tools.Dotnet $Action @buildArguments
    if ($LASTEXITCODE -ne 0) { throw "Android $Action failed with exit $LASTEXITCODE." }
    "Mobile $mode artifacts: $output"
}
finally {
    $env:DOTNET_CLI_HOME = $previousCliHome
    Pop-Location
}
