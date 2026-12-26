# CIM Mobile · Prova de conceito M002

O projeto `CryptoInvestmentManagement.Mobile` fica em `1 - UI` e referencia Domain, Infra e Services. A página roda com dados sintéticos e usa o mesmo roteiro compilado no projeto de testes do núcleo. O identificador `com.gustavomariano.cim.poc` e a raiz `CIM-M002` isolam os dados da prova.

## Compilação

Na raiz do repositório, use um executável do SDK .NET 10 com `CryptoInvestmentManagement.Desktop.slnf` para restaurar, compilar e testar o Desktop. O perfil `CIM Desktop` e o script `scripts/Build-Release.ps1` continuam disponíveis.

No diretório `CryptoInvestmentManagement.Mobile`, use o SDK .NET 11.0.100. `CimMobileTarget` limita o restore à plataforma em validação. O projeto declara `net11.0-android` e `net11.0-ios`. O perfil Release usa CoreCLR, trimming parcial e reflexão JSON padrão desligada. NativeAOT está desabilitado. O ReadyToRun no Android segue o SDK.

~~~powershell
# From the repository root, with the tool paths set as described in MOBILE-FOUNDATION.md.
& ./scripts/Build-MobileAndroid.ps1 -Dotnet $sdk11 -AndroidSdk $androidSdk -JavaSdk $jdk21 -Diagnostics
~~~

O script define `CimMobileDiagnostics=true` e gera o APK de prova ARM64 e x64 em `artifacts/mobile/diagnostics`. Use a plataforma Android 37.0, build-tools 37.0.0, JDK 21 e o workload `maui-android`. Confira o alinhamento do APK com `zipalign -c -P 16 -v 4` e os segmentos ELF das bibliotecas nativas. `adb shell getconf PAGESIZE` confirma o tamanho de página no emulador ou dispositivo. [Preparação das ferramentas](MOBILE-FOUNDATION.md)

Em Mac com Xcode 27.2 para o workload iOS `27.2.11039`, execute no diretório Mobile. [Toolchain iOS](https://github.com/dotnet/macios/releases/tag/dotnet-11.0.1xx-xcode27.2.11039)

~~~sh
dotnet restore -p:CimMobileTarget=ios -p:CimMobileDiagnostics=true
dotnet build -f net11.0-ios -c Release -p:CimMobileTarget=ios -p:CimMobileDiagnostics=true -r iossimulator-arm64
dotnet publish -f net11.0-ios -c Release -p:CimMobileTarget=ios -p:CimMobileDiagnostics=true -r ios-arm64
~~~

Configure assinatura e provisionamento para instalar no iPhone. Registre simulador e dispositivo separadamente. No iPhone, confira as linhas **SQLite native and wallet v4** e **EF Core CRUD and exact decimals** em Release antes de executar o restante do roteiro.

## Roteiro de dispositivo

1. Execute **Run synthetic checks**. Registre os estados e o SQLite. Confira a rosca e a linha, incluindo o dia ausente.
2. Mande o aplicativo ao segundo plano durante uma execução. Confira o cancelamento das etapas pendentes e execute o roteiro novamente após retornar.
3. Force o encerramento e reabra. A linha de reabertura verifica o esquema da carteira sintética anterior.
4. Importe um `CIM-M002-*.db`, confirme a restauração e confira a comparação. Repita cancelando a confirmação. Compartilhe backup, CSV e XLSX e verifique os arquivos recebidos.
5. Execute **Check public Binance** separadamente. A ação usa símbolos fixos de amostra e um cache próprio.

## Fixtures e privacidade

A partir da raiz, execute `SharedDiagnosticFixtureMatchesWindowsReference` em Release no SDK 10 com `CIM_M002_EXPORT_FIXTURES` apontando para um subdiretório de `%TEMP%`. O teste grava `CIM-M002-Desktop.db`, CSV e XLSX. Para receber um backup do Android ou iOS, aponte `CIM_M002_IMPORT_FIXTURE` para a cópia sintética e execute o mesmo teste. A comparação cobre IDs, sequência, decimais, metas, histórico e esquema.

O Android usa `NoBackupFilesDir`, regras de exclusão de backup e transferência e uma área restrita de cache para compartilhamento. O iOS usa `Application Support` com marca de exclusão e inclui `PrivacyInfo.xcprivacy`. A confirmação das proteções do SO depende de testes de backup, restauração e transferência nas duas plataformas.
