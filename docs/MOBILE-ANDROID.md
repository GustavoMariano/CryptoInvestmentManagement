# Executar o CIM Mobile no Windows

Na raiz do repositório, use o PowerShell. A primeira linha lista os AVDs disponíveis. A segunda instala ou atualiza o APK entregue e abre o CIM. A terceira compila o código local antes de abrir.

~~~powershell
./scripts/Run-MobileAndroid.ps1 -ListAvds
./scripts/Run-MobileAndroid.ps1 -AvdName CIM_M002_4K -Apk ./artifacts/mobile-m005/CIM-Mobile-M005-Android-Release.apk
./scripts/Run-MobileAndroid.ps1 -AvdName CIM_M002_4K
~~~

O script reutiliza o AVD selecionado quando já está em execução ou o inicia com janela visível. Aguarda o Android e o instalador de pacotes, verifica páginas de 4 KB e exige o identificador normal do app. Quando o APK difere do instalado, a atualização usa `adb install -r` para preservar os dados. Uma divergência de assinatura é reportada e exige um APK assinado com a mesma chave. Use `-Headless` para uma validação sem janela.

Nesta máquina, a descoberta encontrou `CIM_M002_4K` e os binários isolados usados no M002. A inicialização com janela visível, a abertura do CIM e a atualização com preservação do SQLite foram verificadas em `CIM_M005_QA`, um AVD separado com a mesma imagem Android 16 x64 de 4 KB.

Se o Android registrar um conflito do provedor `MonoRuntimeProvider` após reinstalações sucessivas, encerre o AVD e execute novamente o comando. Uma inicialização nova recuperou a execução no AVD de teste com o SQLite existente.

## Localização das ferramentas

O build seleciona o SDK .NET 11.0.100 e workload set 11.0.100.1 do Mobile. O Android usa Platform 37.0, Build Tools 37.0.0, Platform Tools, emulador e JDK 21. Os argumentos `-Dotnet`, `-AndroidSdk`, `-JavaSdk` e `-AvdHome` permitem indicar caminhos explicitamente. Também são aceitas as variáveis `CIM_MOBILE_DOTNET`, `ANDROID_HOME`, `JAVA_HOME` e `ANDROID_AVD_HOME`.

Para uma instalação portátil durável, use `%LOCALAPPDATA%\CIM-Mobile\toolchain` ou defina `CIM_MOBILE_TOOLS` para o diretório escolhido. O layout esperado usa `dotnet11`, `android-sdk` e, conforme disponíveis, `jdk21`, `cli11`, `android-avd` e `android-user`. O JDK existente em `Program Files\Android\openjdk` é localizado no Windows. As ferramentas temporárias do M002 continuam detectáveis enquanto existirem. [Preparação do SDK e dos workloads](MOBILE-FOUNDATION.md)

## Visual Studio e F5

Na instalação Visual Studio Community 2026 18.11.3 desta máquina, o MSBuild padrão reportou `MSB4236` porque o diretório global contém apenas o SDK .NET 10.0.403 e o projeto Mobile seleciona 11.0.100. Com o SDK portátil no processo e os diretórios Android e JDK informados, o MSBuild do próprio Visual Studio compilou o APK Android Debug. O caminho de saída curto evitou `XAJCW7023` durante a geração de wrappers Java. O F5 da interface do Visual Studio ainda não foi exercitado.

Para preparar uma sessão do IDE, execute os comandos abaixo e abra uma instância nova a partir desse PowerShell. Use o projeto Mobile como inicialização, o alvo Android e o AVD de 4 KB. Uma instância que já estava aberta mantém as variáveis do processo anterior.

~~~powershell
. ./scripts/MobileAndroidTools.ps1
$mobileTools = Find-CimMobileTools -RequireBuild
$env:DOTNET_ROOT = Split-Path -Parent $mobileTools.Dotnet
$env:DOTNET_MSBUILD_SDK_RESOLVER_CLI_DIR = $env:DOTNET_ROOT
$env:DOTNET_CLI_HOME = $mobileTools.CliHome
$env:ANDROID_HOME = $mobileTools.AndroidSdk
$env:JAVA_HOME = $mobileTools.JavaSdk
$env:AndroidSdkDirectory = $mobileTools.AndroidSdk
$env:JavaSdkDirectory = $mobileTools.JavaSdk
$env:ANDROID_AVD_HOME = $mobileTools.AvdHome
$env:ANDROID_USER_HOME = $mobileTools.UserHome
$env:CimMobileTarget = 'android'
$env:UseArtifactsOutput = 'true'
$env:ArtifactsPath = Join-Path (Split-Path -Parent (Get-Location).Path) 'cim-vs'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$ide = & $vswhere -latest -property productPath
& $ide (Resolve-Path ./CryptoInvestmentManagement.Mobile/CryptoInvestmentManagement.Mobile.csproj)
~~~

As variáveis valem apenas para o PowerShell e os processos que ele inicia. O caminho validado para instalar e abrir o app nesta máquina é `Run-MobileAndroid.ps1`.
