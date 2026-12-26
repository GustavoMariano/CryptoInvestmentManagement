# CIM Mobile · Fundação M003 + M004

A solução contém sete projetos. O Mobile permanece em `1 - UI` e referencia Domain, Infra e Services. O filtro `CryptoInvestmentManagement.Desktop.slnf` reúne os seis projetos existentes que o SDK 10 restaura e compila sem workloads mobile. O perfil compartilhado `CIM Desktop` continua disponível.

## Ferramentas e build

- Use o SDK .NET 11.0.100 ou um patch da mesma faixa, selecionado por `CryptoInvestmentManagement.Mobile/global.json`. Para uma instalação local, extraia o arquivo oficial em um diretório estável escolhido pelo usuário e execute o binário desse diretório. A configuração padrão usa o conjunto de workloads `11.0.100.1`. [SDK .NET 11](https://dotnet.microsoft.com/en-us/download/dotnet/11.0) · [Workloads .NET](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-workload-install)
- Prepare o workload `maui-android`, Android SDK Platform 37.0, build-tools 37.0.0, platform-tools e JDK 21. O SDK e o JDK podem ser informados por argumento ou com `ANDROID_HOME` e `JAVA_HOME`. Execute a aquisição de pacotes Android em uma instalação de sua escolha, após revisar os termos do SDK. [Android .NET 11 GA](https://github.com/dotnet/android/releases/tag/37.2.31) · [SDK Manager](https://developer.android.com/tools/sdkmanager)

~~~powershell
# Run once to prepare the selected portable SDK.
Push-Location ./CryptoInvestmentManagement.Mobile
& $sdk11 workload install maui-android
Pop-Location

# From the repository root. Use the SDK 11 executable or set CIM_MOBILE_DOTNET.
& ./scripts/Build-MobileAndroid.ps1 -Dotnet $sdk11 -AndroidSdk $androidSdk -JavaSdk $jdk21
& ./scripts/Build-MobileAndroid.ps1 -Dotnet $sdk11 -AndroidSdk $androidSdk -JavaSdk $jdk21 -Diagnostics
~~~

O script usa a pasta do Mobile para selecionar o SDK e gera saídas separadas em `artifacts/mobile/app` e `artifacts/mobile/diagnostics`. O build Release conserva CoreCLR, trimming parcial, NativeAOT desligado e a reflexão JSON padrão desligada. A distribuição de teste é APK para ARM64 e x64. O build `-Diagnostics` equivale a `-p:CimMobileDiagnostics=true` e mantém o protocolo M002. Para instalar localmente, use `adb -s <serial> install -r <apk>` em um dispositivo de teste.

O guia de execução cobre a descoberta da instalação isolada, o emulador de 4 KB e o Visual Studio. [Executar o CIM Mobile no Windows](MOBILE-ANDROID.md)

Para iOS, use Mac com Xcode compatível, instale o workload `maui-ios` com o SDK 11 selecionado dentro de `CryptoInvestmentManagement.Mobile` e adote `-p:CimMobileTarget=ios`. O mesmo parâmetro `CimMobileDiagnostics` seleciona a prova. A validação Release em iPhone ARM64 exige assinatura e provisionamento. [Pack iOS 27.2.11039](https://github.com/dotnet/macios/releases/tag/dotnet-11.0.1xx-xcode27.2.11039)

## Aplicativo e armazenamento

O APK normal usa `com.gustavomariano.cim` e a raiz privada `CIM`. A prova usa `com.gustavomariano.cim.poc` e a raiz `CIM-M002`. O código e as fixtures diagnósticas ficam fora da compilação normal. Android usa `NoBackupFilesDir` e regras de exclusão de backup e transferência. iOS marca a raiz em Application Support para exclusão de backup. Essas configurações exigem validação física do backup do sistema operacional.

MAUI Shell usa uma barra inferior com cinco rotas fixas. As páginas são criadas sob demanda dentro de um escopo por janela. Os nomes visíveis acompanham o idioma e as rotas permanecem estáveis. O estado inicial é Carteira, escuro e en-US. As preferências refinam somente `theme` e `language` do JSON v1 existente. Os recursos de tradução usam en-US e pt-BR e a apresentação monetária usa USD e o formatador decimal do núcleo. Em Configurações, o navegador padrão é acionado pelo botão explícito do LinkedIn.

A inicialização abre ou cria a carteira SQLite v4 e publica a avaliação local antes da tentativa de rede. O ciclo de atividade cancela o trabalho ao suspender, espera a execução anterior sair antes de retomar e reavalia a idade do cache. Carteira vazia não dispara consulta. A Carteira apresenta a avaliação, a distribuição e as posições individuais e permite adicionar, editar ou excluir registros. Simuladores, Metas e Histórico mantêm suas páginas preparatórias.

A compilação copia as matrizes oficiais para a pasta intermediária e gera os recursos nativos de ícone e splash. Os cinco ícones de navegação usam as geometrias correspondentes do WPF. [Marca oficial](../CryptoInvestmentManagement.Desktop/Assets/Branding/README.txt) · [Navegação MAUI Shell](https://learn.microsoft.com/en-us/dotnet/maui/fundamentals/shell/tabs?view=net-maui-11.0)
