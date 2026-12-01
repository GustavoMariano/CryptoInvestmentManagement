function Find-CimMobileTools {
    param([string]$Dotnet, [string]$AndroidSdk, [string]$JavaSdk, [string]$AvdHome, [switch]$RequireBuild)

    $onWindows = $env:OS -eq 'Windows_NT'
    $exe = if ($onWindows) { '.exe' } else { '' }
    $roots = @($env:CIM_MOBILE_TOOLS)
    if ($env:LOCALAPPDATA) { $roots += Join-Path $env:LOCALAPPDATA 'CIM-Mobile/toolchain' }
    if ($env:TEMP) {
        $roots += @(Get-ChildItem -LiteralPath $env:TEMP -Directory -Filter 'CIM-M002-*' |
            Sort-Object LastWriteTime -Descending | Select-Object -ExpandProperty FullName)
    }
    $portable = $roots | Where-Object {
        $_ -and (Test-Path -LiteralPath (Join-Path $_ "android-sdk/platform-tools/adb$exe"))
    } | Select-Object -First 1

    if (!$AndroidSdk) { $AndroidSdk = $env:ANDROID_SDK_ROOT }
    if (!$AndroidSdk -and $portable) { $AndroidSdk = Join-Path $portable 'android-sdk' }
    if (!$AndroidSdk -and $env:LOCALAPPDATA) { $AndroidSdk = Join-Path $env:LOCALAPPDATA 'Android/Sdk' }
    if (!$AndroidSdk -or !(Test-Path -LiteralPath (Join-Path $AndroidSdk "platform-tools/adb$exe"))) {
        throw 'Provide the Android SDK with Platform Tools via -AndroidSdk, ANDROID_HOME or CIM_MOBILE_TOOLS.'
    }
    $AndroidSdk = (Resolve-Path -LiteralPath $AndroidSdk).ProviderPath

    $cliHome = $env:DOTNET_CLI_HOME
    if ($RequireBuild) {
        if (!$Dotnet -and $portable -and (Test-Path -LiteralPath (Join-Path $portable "dotnet11/dotnet$exe"))) {
            $Dotnet = Join-Path $portable "dotnet11/dotnet$exe"
        }
        if (!$Dotnet) { $Dotnet = 'dotnet' }
        $Dotnet = (Get-Command $Dotnet -CommandType Application | Select-Object -First 1).Source
        if (!$cliHome -and $portable) {
            $portableDotnet = Join-Path $portable "dotnet11/dotnet$exe"
            if ($Dotnet -eq $portableDotnet) { $cliHome = Join-Path $portable 'cli11' }
        }

        if (!$JavaSdk -and $portable -and (Test-Path -LiteralPath (Join-Path $portable "jdk21/bin/javac$exe"))) {
            $JavaSdk = Join-Path $portable 'jdk21'
        }
        if (!$JavaSdk -and $onWindows) {
            $jdkRoot = Join-Path $env:ProgramFiles 'Android/openjdk'
            if (Test-Path -LiteralPath $jdkRoot) {
                $JavaSdk = Get-ChildItem -LiteralPath $jdkRoot -Directory -Filter 'jdk-21*' |
                    Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
            }
        }
        if (!$JavaSdk -or !(Test-Path -LiteralPath (Join-Path $JavaSdk "bin/javac$exe"))) {
            throw 'Provide an OpenJDK 21 directory via -JavaSdk, JAVA_HOME or CIM_MOBILE_TOOLS.'
        }
        $JavaSdk = (Resolve-Path -LiteralPath $JavaSdk).ProviderPath
        if (!(Test-Path -LiteralPath (Join-Path $AndroidSdk 'platforms/android-37.0/android.jar'))) {
            throw 'The selected Android SDK requires Platform 37.0 for this build.'
        }
    }

    $userHome = $env:ANDROID_USER_HOME
    if (!$userHome -and $portable -and (Test-Path -LiteralPath (Join-Path $portable 'android-user'))) {
        $userHome = Join-Path $portable 'android-user'
    }
    if (!$AvdHome) { $AvdHome = $env:ANDROID_AVD_HOME }
    if (!$AvdHome -and $portable -and (Test-Path -LiteralPath (Join-Path $portable 'android-avd'))) {
        $AvdHome = Join-Path $portable 'android-avd'
    }

    [pscustomobject]@{
        Dotnet = $Dotnet
        CliHome = $cliHome
        JavaSdk = $JavaSdk
        AndroidSdk = $AndroidSdk
        Adb = Join-Path $AndroidSdk "platform-tools/adb$exe"
        Emulator = Join-Path $AndroidSdk "emulator/emulator$exe"
        Aapt = Join-Path $AndroidSdk "build-tools/37.0.0/aapt$exe"
        AvdHome = $AvdHome
        UserHome = $userHome
    }
}
