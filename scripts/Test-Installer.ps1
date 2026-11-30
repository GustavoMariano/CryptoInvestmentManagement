[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PublishedDirectory,
    [Parameter(Mandatory)][string]$SyntheticWallet,
    [Parameter(Mandatory)][string]$EmptyWalletDatabase,
    [string]$InnoCompiler = 'ISCC.exe'
)

$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
$published = (Resolve-Path -LiteralPath $PublishedDirectory).Path
$wallet = (Resolve-Path -LiteralPath $SyntheticWallet).Path
$emptyWalletSource = (Resolve-Path -LiteralPath $EmptyWalletDatabase).Path
$temp = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath([IO.Path]::GetTempPath()))
if (!$wallet.StartsWith("$temp\", [StringComparison]::OrdinalIgnoreCase) -or
    !$emptyWalletSource.StartsWith("$temp\", [StringComparison]::OrdinalIgnoreCase) -or
    ![IO.File]::Exists((Join-Path $wallet 'Data/CIM.db'))) {
    throw 'Supply a synthetic, temporary CIM wallet with Data/CIM.db.'
}

$registration = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{0939D759-5773-4078-A886-BE29D0A20D12}_is1'
if (Test-Path -LiteralPath $registration) { throw 'An installer fixture is already registered.' }
$root = [IO.Directory]::CreateTempSubdirectory('CIM-Installer-Test-').FullName
$fixtureInstall = Join-Path $root 'Programs/CIM'
$fixtureData = Join-Path $root 'Profile/CryptoInvestmentManagement'
$uninstaller = Join-Path $fixtureInstall 'unins000.exe'
$legacyPayload = [IO.Directory]::CreateDirectory((Join-Path $root 'previous-payload')).FullName
$null = [IO.Directory]::CreateDirectory($fixtureData)
$compiler = (Get-Command $InnoCompiler -CommandType Application).Source
[xml]$version = Get-Content -LiteralPath (Join-Path $repository 'Version.props')
$publisher = $version.Project.PropertyGroup.Authors
$results = [Collections.Generic.List[object]]::new()
$process = $null

function Require([bool]$Condition, [string]$Name) {
    if (!$Condition) { throw "Failed: $Name. Evidence: $root" }
    $results.Add([pscustomobject]@{ Scenario = $Name; Passed = $true })
}

function Invoke-Installer([string]$Executable, [string]$Step, [string[]]$Extra = @()) {
    $log = Join-Path $root "$Step.log"
    $arguments = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',('/LOG="{0}"' -f $log)) + $Extra
    $job = Start-Process -FilePath $Executable -ArgumentList $arguments -PassThru -Wait -WindowStyle Hidden
    return $job.ExitCode
}

function Build-Fixture([string]$Release, [string]$Payload) {
    $output = [IO.Directory]::CreateDirectory((Join-Path $root "setup-$Release")).FullName
    $arguments = @(
        "/DReleaseVersion=$Release", '/DProductName=Crypto Investment Management', '/DFileVersion=2.0.0.0', "/DPublisher=$publisher",
        "/DPublishPath=$Payload", "/DOutputPath=$output", "/DFixtureRoot=$root", (Join-Path $repository 'installer/CIM.iss')
    )
    & $compiler @arguments | Set-Content -LiteralPath (Join-Path $output 'compiler.log')
    if ($LASTEXITCODE -ne 0) { throw "Fixture compilation failed. See $output/compiler.log." }
    return Join-Path $output "CIM-$Release-Windows-x64-Setup.exe"
}

function Snapshot([string]$Directory) {
    return @(Get-ChildItem -LiteralPath $Directory -File -Recurse | ForEach-Object {
        "$([IO.Path]::GetRelativePath($Directory, $_.FullName))|$($_.Length)|$((Get-FileHash -LiteralPath $_.FullName).Hash)"
    } | Sort-Object)
}

function Test-Snapshot([string]$Directory, [string[]]$Expected) {
    return ((Snapshot $Directory) -join "`n") -ceq ($Expected -join "`n")
}

function Read-Shortcut([string]$Location) {
    return (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path $root "Shortcuts/$Location/CIM.lnk"))
}

try {
    [IO.File]::WriteAllText((Join-Path $legacyPayload 'previous-only.txt'), 'Previous synthetic version')
    foreach ($folder in 'Data','Backups','Cache','Settings','Logs') {
        $source = Join-Path $wallet $folder
        $destination = [IO.Directory]::CreateDirectory((Join-Path $fixtureData $folder)).FullName
        if (Test-Path -LiteralPath $source) {
            Get-ChildItem -LiteralPath $source -File | Where-Object Name -notmatch '\.(lock|cim-lock)$' | Copy-Item -Destination $destination
        }
    }
    Copy-Item -LiteralPath (Join-Path $fixtureData 'Data/CIM.db') -Destination (Join-Path $fixtureData 'Backups/internal.db')
    [IO.File]::WriteAllText((Join-Path $fixtureData 'Logs/installer-fixture.log'), 'Synthetic log')
    $outside = [IO.Directory]::CreateDirectory((Join-Path $root 'External')).FullName
    Copy-Item -LiteralPath (Join-Path $fixtureData 'Data/CIM.db') -Destination (Join-Path $outside 'external-backup.db')
    foreach ($name in 'export.xlsx','export.csv','unrelated-application.txt') {
        [IO.File]::WriteAllText((Join-Path $outside $name), "Synthetic $name")
    }
    $before = Snapshot $fixtureData
    $outsideBefore = Snapshot $outside
    $old = Build-Fixture '2.0.0-rc.0' $legacyPayload
    $current = Build-Fixture '2.0.0-rc.1' $published
    Require ((Invoke-Installer $old '01-install-old' @('/LANG=en','/TASKS=desktopicon')) -eq 0) 'Unprivileged clean install with English and desktop shortcut'
    Require ((Get-ItemProperty -LiteralPath $registration).DisplayVersion -eq '2.0.0-rc.0') 'Per-user registration of the previous fixture'
    Require ((Invoke-Installer $current '02-reject-data-destination' @(('/DIR="{0}"' -f $fixtureData))) -ne 0) 'Reject the application data folder as install target'
    Require (Test-Snapshot $fixtureData $before) 'Data unchanged after rejected install'
    Require ((Invoke-Installer $current '03-upgrade' @('/LANG=ptbr','/TASKS=desktopicon')) -eq 0) 'Upgrade to rc.1 with Brazilian Portuguese'
    $registered = Get-ItemProperty -LiteralPath $registration
    Require ($registered.Publisher -eq $publisher -and !$registered.HelpLink) 'Developer identified as publisher without a support link'
    Require ($registered.DisplayVersion -eq '2.0.0-rc.1' -and $registered.InstallLocation.TrimEnd('\') -eq $fixtureInstall) 'Upgrade retained directory and per-user identity'
    Require (Test-Snapshot $fixtureData $before) 'Upgrade preserved the full wallet'
    $start = Read-Shortcut 'Start'
    $desktop = Read-Shortcut 'Desktop'
    Require ($start.TargetPath -eq $desktop.TargetPath -and $start.Arguments -eq $desktop.Arguments -and
        $start.TargetPath.StartsWith("$fixtureInstall\", [StringComparison]::OrdinalIgnoreCase)) 'Both shortcuts point to the same installed WPF executable and temporary wallet'
    $application = Get-Item -LiteralPath $start.TargetPath
    Require ($application.VersionInfo.ProductVersion -eq '2.0.0-rc.1') 'Installed application version'

    # Exercise the actual desktop executable separately from the data integrity comparisons.
    $empty = [IO.Directory]::CreateDirectory((Join-Path $root 'EmptyAppProfile')).FullName
    $emptyData = [IO.Directory]::CreateDirectory((Join-Path $empty 'Data')).FullName
    Copy-Item -LiteralPath $emptyWalletSource -Destination (Join-Path $emptyData 'CIM.db')
    $process = Start-Process -FilePath $application.FullName -ArgumentList @('--validation-root', ('"{0}"' -f $empty)) -PassThru -WindowStyle Normal
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do { Start-Sleep -Milliseconds 100; $process.Refresh() } until ($process.HasExited -or $process.MainWindowTitle -eq 'CIM' -or $timer.Elapsed.TotalSeconds -gt 15)
    Require (!$process.HasExited -and $process.MainWindowHandle -ne [IntPtr]::Zero -and $process.MainWindowTitle -eq 'CIM') 'Installed self-contained WPF starts against an empty test profile'
    $module = $process.Modules | Where-Object ModuleName -eq 'coreclr.dll' | Select-Object -First 1
    Require ($module.FileName.StartsWith($application.DirectoryName, [StringComparison]::OrdinalIgnoreCase)) 'Installed process loaded its bundled CoreCLR'
    Require ((Invoke-Installer $current '04-refuse-running' @('/LANG=en')) -ne 0) 'Installer refuses to replace a running application'
    Require (!$process.HasExited) 'Running application was not terminated by installer'
    $null = $process.CloseMainWindow()
    if (!$process.WaitForExit(8000)) { $null = $process.CloseMainWindow() }
    Require ($process.WaitForExit(8000)) 'Application closed normally before maintenance'
    $process.Dispose()
    $process = $null

    $previousTarget = $start.TargetPath
    Require ((Invoke-Installer $current '05-reinstall' @('/LANG=ptbr','/TASKS=desktopicon')) -eq 0) 'Same version reinstall'
    Require ((Read-Shortcut 'Start').TargetPath -ne $previousTarget) 'Same version reinstall staged a separate payload'
    Require (Test-Snapshot $fixtureData $before) 'Reinstall preserved wallet data'
    Require ((Invoke-Installer $uninstaller '06-standard-silent') -eq 0) 'Silent standard uninstall'
    Require ((!(Test-Path -LiteralPath $registration)) -and (!(Test-Path -LiteralPath $fixtureInstall))) 'Program files and registration removed'
    Require (Test-Snapshot $fixtureData $before) 'Standard uninstall preserved database, settings, cache, logs and internal backup'
    Require ((Invoke-Installer $current '07-reinstall-after-standard' @('/LANG=en','/TASKS=desktopicon')) -eq 0) 'Reinstall after standard removal'
    Require (Test-Snapshot $fixtureData $before) 'Existing synthetic wallet still available'

    $locked = [IO.File]::Open((Join-Path $fixtureData 'Data/CIM.db'), [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        Require ((Invoke-Installer $uninstaller '08-refuse-locked' @('/FIXTUREPURGE')) -ne 0) 'Complete uninstall rejects a locked database'
    } finally { $locked.Dispose() }
    Require ((Test-Path -LiteralPath $uninstaller) -and (Test-Snapshot $fixtureData $before)) 'Locked file abort kept installation and data'

    $link = Join-Path $fixtureData 'Cache/redirect'
    $junction = New-Item -Path $link -ItemType Junction -Target $outside
    try {
        Require ((Invoke-Installer $uninstaller '09-refuse-junction' @('/FIXTUREPURGE')) -ne 0) 'Complete uninstall rejects a junction'
        Require (Test-Snapshot $outside $outsideBefore) 'Junction target preserved byte for byte'
    } finally { $junction.Delete() }
    Require (Test-Snapshot $fixtureData $before) 'Junction preflight preserved wallet'

    $readonly = Get-Item -LiteralPath (Join-Path $fixtureData 'Backups/internal.db')
    $readonly.IsReadOnly = $true
    try {
        Require ((Invoke-Installer $uninstaller '10-refuse-readonly' @('/FIXTUREPURGE')) -ne 0) 'Complete uninstall reports a read-only file'
    } finally { $readonly.IsReadOnly = $false }
    Require (Test-Snapshot $fixtureData $before) 'Read-only preflight preserved wallet'
    Require ((Invoke-Installer $uninstaller '11-complete' @('/FIXTUREPURGE')) -eq 0) 'Complete uninstall using the fixture-only approval path'
    Require (!(Test-Path -LiteralPath $fixtureData)) 'Complete uninstall removed all managed data, including the SQLite wallet'
    Require (Test-Snapshot $outside $outsideBefore) 'External backup, XLSX, CSV and unrelated file preserved'
    Require ((Invoke-Installer $current '12-reinstall-after-complete' @('/LANG=en')) -eq 0) 'Reinstall after complete removal'
    Require (!(Test-Path -LiteralPath $fixtureData)) 'Installer left the absent wallet ready for first run'
} finally {
    if ($process -and !$process.HasExited) { $null = $process.CloseMainWindow(); $null = $process.WaitForExit(5000) }
    if ((Test-Path -LiteralPath $registration) -and (Test-Path -LiteralPath $uninstaller)) {
        $null = Invoke-Installer $uninstaller '13-cleanup-standard'
    }
    $results | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $root 'installer-tests.json') -Encoding utf8
    Write-Output "EVIDENCE=$root"
}
