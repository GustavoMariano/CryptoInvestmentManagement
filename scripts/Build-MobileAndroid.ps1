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
if (!$Dotnet) { $Dotnet = 'dotnet' }
$dotnetExecutable = (Get-Command $Dotnet -CommandType Application).Source

if (!$AndroidSdk) { $AndroidSdk = $env:ANDROID_SDK_ROOT }
if (!$AndroidSdk -or !(Test-Path -LiteralPath (Join-Path $AndroidSdk 'platforms/android-37.0/android.jar'))) {
    throw 'Provide the Android SDK with Platform 37.0 via -AndroidSdk, ANDROID_HOME or ANDROID_SDK_ROOT.'
}
$compiler = if ($env:OS -eq 'Windows_NT') { 'bin/javac.exe' } else { 'bin/javac' }
if (!$JavaSdk -or !(Test-Path -LiteralPath (Join-Path $JavaSdk $compiler))) {
    throw 'Provide an OpenJDK 21 directory via -JavaSdk or JAVA_HOME.'
}
$AndroidSdk = (Resolve-Path -LiteralPath $AndroidSdk).ProviderPath
$JavaSdk = (Resolve-Path -LiteralPath $JavaSdk).ProviderPath
if (!$OutputRoot) { $OutputRoot = Join-Path $repository 'artifacts/mobile' }
$mode = if ($Diagnostics) { 'diagnostics' } else { 'app' }
$output = Join-Path ($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputRoot)) $mode
$diagnosticsProperty = if ($Diagnostics) { 'true' } else { 'false' }

Push-Location -LiteralPath (Join-Path $repository 'CryptoInvestmentManagement.Mobile')
try {
    $version = & $dotnetExecutable --version
    if ($LASTEXITCODE -ne 0 -or $version -notmatch '^11\.0\.1\d\d$') {
        throw 'Select a compatible .NET 11 SDK via -Dotnet or CIM_MOBILE_DOTNET and install its maui-android workload.'
    }

    & $dotnetExecutable $Action -f net11.0-android -c $Configuration --artifacts-path $output --tl:off `
        -p:CimMobileTarget=android "-p:CimMobileDiagnostics=$diagnosticsProperty" -p:NuGetAuditMode=all `
        "-p:AndroidSdkDirectory=$AndroidSdk" "-p:JavaSdkDirectory=$JavaSdk"
    if ($LASTEXITCODE -ne 0) { throw "Android $Action failed with exit $LASTEXITCODE." }
    "Mobile $mode artifacts: $output"
}
finally {
    Pop-Location
}
