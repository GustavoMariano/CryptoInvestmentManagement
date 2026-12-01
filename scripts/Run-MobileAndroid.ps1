[CmdletBinding()]
param(
    [string]$Apk,
    [string]$AvdName,
    [string]$AvdHome,
    [string]$Dotnet = $env:CIM_MOBILE_DOTNET,
    [string]$AndroidSdk = $env:ANDROID_HOME,
    [string]$JavaSdk = $env:JAVA_HOME,
    [ValidateRange(30,600)][int]$BootTimeoutSeconds = 150,
    [switch]$ListAvds,
    [switch]$Headless
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'MobileAndroidTools.ps1')
$repository = Split-Path -Parent $PSScriptRoot
$tools = Find-CimMobileTools -Dotnet $Dotnet -AndroidSdk $AndroidSdk -JavaSdk $JavaSdk -AvdHome $AvdHome
$original = @{}
foreach ($name in 'ANDROID_HOME','ANDROID_SDK_ROOT','ANDROID_AVD_HOME','ANDROID_USER_HOME') {
    $original[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}

function Get-EmulatorDevices {
    & $tools.Adb devices | ForEach-Object {
        if ($_ -match '^(emulator-\d+)\s+(\S+)') {
            [pscustomobject]@{ Serial = $Matches[1]; State = $Matches[2] }
        }
    }
}

try {
    $env:ANDROID_HOME = $env:ANDROID_SDK_ROOT = $tools.AndroidSdk
    if ($tools.AvdHome) { $env:ANDROID_AVD_HOME = $tools.AvdHome }
    if ($tools.UserHome) { $env:ANDROID_USER_HOME = $tools.UserHome }
    if (!(Test-Path -LiteralPath $tools.Emulator)) { throw 'The selected Android SDK does not contain the emulator.' }
    $available = @(& $tools.Emulator -list-avds | Where-Object { $_.Trim() })
    if ($LASTEXITCODE -ne 0) { throw 'Could not list Android Virtual Devices.' }
    if ($ListAvds) { $available; return }
    if (!$AvdName -and $available -contains 'CIM_M002_4K') { $AvdName = 'CIM_M002_4K' }
    if (!$AvdName -and $available.Count -eq 1) { $AvdName = $available[0] }
    if (!$AvdName -or $AvdName -notin $available) {
        throw "Select a configured 4 KB emulator with -AvdName. Available: $($available -join ', ')"
    }

    if (!$Apk) {
        & (Join-Path $PSScriptRoot 'Build-MobileAndroid.ps1') -Dotnet $Dotnet -AndroidSdk $tools.AndroidSdk -JavaSdk $JavaSdk
        $published = Join-Path $repository 'artifacts/mobile/app/publish'
        $Apk = Get-ChildItem -LiteralPath $published -Recurse -File -Filter 'com.gustavomariano.cim-Signed.apk' |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
    }
    if (!$Apk) { throw 'The normal signed APK was not found.' }
    $Apk = (Resolve-Path -LiteralPath $Apk).ProviderPath
    if (!(Test-Path -LiteralPath $tools.Aapt)) { throw 'Android Build Tools 37.0.0 are required to verify the APK.' }
    $id = 'com.gustavomariano.cim'
    $badging = & $tools.Aapt dump badging $Apk
    if ($LASTEXITCODE -ne 0 -or $badging[0] -notmatch "^package: name='$([regex]::Escape($id))' ") {
        throw 'Select the signed APK of the normal CIM app.'
    }

    $devices = @(Get-EmulatorDevices)
    $serial = $devices | Where-Object {
        if ($_.State -ne 'device') { return $false }
        $name = & $tools.Adb -s $_.Serial emu avd name | Select-Object -First 1
        $name -eq $AvdName
    } | Select-Object -First 1 -ExpandProperty Serial
    $process = $null
    if (!$serial) {
        $port = 5562..5584 | Where-Object { ($_ % 2 -eq 0) -and ("emulator-$_" -notin $devices.Serial) } | Select-Object -First 1
        if (!$port) { throw 'No free emulator port was found.' }
        $serial = "emulator-$port"
        $arguments = @('-avd',$AvdName,'-port',$port,'-gpu','swiftshader','-feature','-Vulkan','-no-snapshot','-no-boot-anim')
        if ($Headless) { $arguments += '-no-window','-no-audio' }
        $launch = @{ FilePath = $tools.Emulator; ArgumentList = $arguments; PassThru = $true }
        if ($Headless -and $env:OS -eq 'Windows_NT') { $launch.WindowStyle = 'Hidden' }
        $process = Start-Process @launch
    }

    $deadline = [DateTimeOffset]::UtcNow.AddSeconds($BootTimeoutSeconds)
    $ready = $false
    while ([DateTimeOffset]::UtcNow -lt $deadline) {
        if ($process -and $process.HasExited -and $process.ExitCode -ne 0) { throw "The emulator exited with code $($process.ExitCode)." }
        if ((Get-EmulatorDevices | Where-Object { $_.Serial -eq $serial -and $_.State -eq 'device' }) -and
            ((& $tools.Adb -s $serial shell getprop sys.boot_completed) -eq '1') -and
            ((& $tools.Adb -s $serial shell service check package) -match ': found$')) {
            $ready = $true
            break
        }
        Start-Sleep -Seconds 2
    }
    if (!$ready) { throw "Android AVD '$AvdName' did not boot within $BootTimeoutSeconds seconds." }
    $name = & $tools.Adb -s $serial emu avd name | Select-Object -First 1
    if ($name -ne $AvdName) { throw "Unexpected emulator '$name' at $serial." }
    $pageSize = & $tools.Adb -s $serial shell getconf PAGESIZE
    if ($pageSize -ne '4096') { throw "Expected a 4 KB emulator, but '$AvdName' reports $pageSize bytes per page." }

    $installedPath = & $tools.Adb -s $serial shell pm path $id | Where-Object { $_ -like 'package:*/base.apk' } |
        Select-Object -First 1
    $installedHash = if ($installedPath) {
        $result = & $tools.Adb -s $serial shell sha256sum $installedPath.Substring('package:'.Length) 2>$null
        if ($LASTEXITCODE -eq 0) { ($result -split '\s+', 2)[0] }
    }
    if ($installedHash -ne (Get-FileHash -LiteralPath $Apk).Hash) {
        & $tools.Adb -s $serial install --no-streaming -r $Apk
        if ($LASTEXITCODE -ne 0) { throw 'Could not install or update the APK. Android may require the same signing key as the existing app.' }
    }
    $component = & $tools.Adb -s $serial shell cmd package resolve-activity --brief $id | Select-Object -Last 1
    if (!$component -or $component -notlike "$id/*") { throw 'The CIM launcher activity was not found.' }
    $launchResult = & $tools.Adb -s $serial shell am start -W -n $component
    $launchResult
    if ($LASTEXITCODE -ne 0 -or ($launchResult -notcontains 'Status: ok')) { throw 'Android could not open CIM.' }
    $foreground = & $tools.Adb -s $serial shell dumpsys activity activities |
        Select-String -Pattern 'topResumedActivity' | Select-Object -First 1 -ExpandProperty Line
    if ($foreground -notmatch "$([regex]::Escape($id))/") {
        throw 'CIM did not reach the foreground. Inspect the Android crash log before retrying.'
    }
    "CIM is ready on $AvdName ($serial, $pageSize-byte pages)."
}
finally {
    foreach ($name in $original.Keys) {
        [Environment]::SetEnvironmentVariable($name, $original[$name], 'Process')
    }
}
