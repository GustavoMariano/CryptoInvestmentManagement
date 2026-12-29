# Arquitetura e integração do CIM 2.0

O CIM usa armazenamento local e preços em USD. WPF e MAUI oferecem Carteira, importação Binance, Simuladores, Metas, Histórico e Configurações. O núcleo compartilhado usa .NET 10 e SQLite v8. O projeto Desktop fica na pasta lógica `1 - UI` da solução e usa o perfil compartilhado `CIM Desktop` no Visual Studio.

## Responsabilidades e dependências

| Projeto | Responsabilidade | Referências de projeto |
|---|---|---|
| Domain | Posições, avaliação em USD, agregações, simuladores, regras de metas e consolidação histórica | Nenhuma |
| Infra | SQLite, migração, resguardo e restauração da carteira, cache, configurações, logs e gravação atômica | Domain |
| Services | Avaliação e revisão da carteira, cotações, CRUD de posições e metas, histórico e exportação | Domain, Infra |
| Desktop | Shell WPF, Carteira, Simuladores, Metas, Histórico, Configurações e composição dos serviços | Domain, Infra, Services |
| Mobile | Interface MAUI, dashboard e CRUD da Carteira, armazenamento privado, preferências e diagnóstico opt-in | Domain, Infra, Services |
| Tests | Regras financeiras, SQLite temporário, concorrência, transporte sintético e artefatos de exportação | Domain, Infra, Services |
| Desktop.Tests | Painel, preferências, edição, traduções e atualização de cotações com dados sintéticos | Desktop |

A interface recebe uma avaliação com `PortfolioSummary`, `PositionValuation` e `MarketSnapshot`. Os cálculos, os serviços, a persistência e a migração de carteiras legadas funcionam independentemente da interface. Cada operação de persistência abre e descarta sua própria conexão ou contexto.

O Mobile usa o SDK 11 e mantém a prova M002 em um build com identificador e armazenamento próprios. O filtro `CryptoInvestmentManagement.Desktop.slnf` seleciona a compilação do Desktop no SDK 10. [Fundação Mobile](MOBILE-FOUNDATION.md)

No Mobile, `MobileServices` publica a avaliação local em `PortfolioState` e coordena uma atualização de cotações por vez. As gravações usam a revisão da carteira capturada ao abrir a edição. Após a confirmação da gravação, a atualização de cotações é cancelada e a avaliação local é publicada novamente. O dashboard e os detalhes usam o mesmo `PortfolioSnapshot`. O agrupamento por símbolo é aplicado à distribuição e a lista mantém todos os IDs originais. [Execução no Windows](MOBILE-ANDROID.md)

## Avaliação em USD

- O preço médio de uma posição é o capital dividido pela quantidade. O patrimônio é quantidade vezes cotação. O lucro é patrimônio menos capital e a rentabilidade usa o lucro dividido pelo capital. O consolidado usa os totais e a participação patrimonial exige avaliação integral.
- O patrimônio parcial e o gráfico usam as posições avaliáveis. O lucro e a rentabilidade da apresentação consolidada usam posições com custo e cotação comparáveis. A cobertura exibida distingue esses conjuntos. Ausência de preço é representada por `null`. Uma cotação hipotética zero em projeções representa perda total.
- A participação no capital usa a soma dos capitais conhecidos, incluindo estimativas. Com custos desconhecidos, a interface identifica cobertura parcial e exibe a participação das posições que têm custo. Capital conhecido igual a zero tem participação zero quando a base é positiva. Uma base zero ou indisponível deixa o percentual indisponível.
- Os contratos financeiros usam `decimal`. `DecimalPrecision` combina coeficientes decimais para evitar arredondamentos intermediários em expressões compostas e sinaliza limites representáveis. A venda por percentual informa `PrecisionLimit` se a quantidade vendida ou remanescente não puder representar a operação. Custos proporcionais recorrentes admitem aproximação, conservando o capital entre as duas parcelas.
- Metas de carteira cobrem patrimônio, lucro e rentabilidade. Metas por ativo cobrem quantidade, preço médio ponderado e cotação. Metas por posição cobrem patrimônio, lucro e rentabilidade. A avaliação distingue ausência de referência, posição excluída e qualidade da cotação. O progresso bruto e o visual têm contratos próprios.

## Carteira e arquivos locais

| Caminho relativo a `%LocalAppData%\CryptoInvestmentManagement` | Uso |
|---|---|
| `Data\CIM.db` | Carteira principal, metas, resumos e posições históricas |
| `Data\CIM.db.cim-lock` | Exclusão mútua de operações da carteira e identificação da revisão publicada |
| `Cache\market-binance-v1.db` | Últimas cotações conhecidas para os ativos consultados |
| `Settings\settings.json` | Atualização automática, intervalo de 5, 15 ou 30 minutos, histórico, tema, idioma e estado do menu lateral |
| `Logs\cim.log` e até duas gerações | Diagnóstico local com metadados de erro e rotação por tamanho |

O SQLite v8 preserva IDs, metas, histórico, cotações manuais e decimais canônicos em texto. O capital remanescente desconhecido é `NULL`. A importação Binance calcula cada CSV independentemente, faz backup validado e grava em transação. Ativos ausentes do CSV são preservados. A importação não mantém registros de lotes. O banco operacional é compartilhado por Debug e Release sob o mesmo perfil e identidade do aplicativo.

O backup usa a API de cópia do SQLite e valida o arquivo temporário antes de promovê-lo. A restauração aceita backups v4 a v8 e usa o schema v8 no destino, preservando o arquivo de origem. Arquivos de versões futuras e esquemas incompatíveis são rejeitados. Para um banco ativo ilegível, um backup válido pode ser restaurado para um novo caminho por `WalletDatabase`.

Em carregamentos e atualizações, a avaliação carrega a revisão da carteira. Uma alteração de posição, uma alteração do alvo legado ou uma restauração invalida a revisão anterior. `PortfolioService.IsCurrent` permite verificá-la antes de apresentar o resultado. Uma atualização obsoleta gera `PortfolioSnapshotOutdatedException`. Um conflito que ainda esteja em andamento pode ser reportado como carteira ou arquivo em uso.

## Cotações e histórico

O fluxo consulta os endpoints públicos de catálogo e preços em `data-api.binance.vision`. Usa o catálogo de pares Spot ativos, prioriza USD e converte preços em USDT apenas quando encontra taxa válida na mesma resposta de preços. O catálogo pode ser reutilizado durante a validade configurada de uma hora. A atualização em lote omite carteira, símbolos do usuário, valores, corpo e credenciais da requisição. São tratados cancelamento, timeout, falhas por ativo, retomada conforme `Retry-After`, uso de cache e envelhecimento. [Documentação de dados públicos da Binance](https://developers.binance.com/en/docs/products/spot/faqs/market_data_only)

Com o histórico habilitado, o núcleo registra somente avaliações realizadas, uma por data civil local. Guarda o horário UTC e o deslocamento. Resumo e detalhes são gravados juntos e ficam independentes das posições atuais. Intervalos incluem as duas datas, as séries ficam ordenadas pelo dia civil e `GetLatest` ordena pela avaliação UTC, inclusive depois de mudança de fuso. Desabilitar o histórico preserva a consulta e impede novas gravações após a mudança. A exclusão exige autorização do chamador.

## Contratos para WPF

`DesktopServices` compõe os serviços uma vez e cancela as operações vinculadas a `ShutdownToken` no encerramento. `WalletStartup.PrepareAsync` valida o banco existente em segundo plano e oferece criação, importação legada ou restauração explícitas quando o banco ainda não existe. A recuperação de um banco ilegível grava uma cópia validada em outro caminho com `RestoreBackupToNewWallet`. O usuário pode reabrir a carteira padrão após recuperar seus arquivos.

| Fluxo | Projeto e contrato público | Entrada e saída | Dependências e estados |
|---|---|---|---|
| Inicialização | Infra · `WalletDatabase.InitializeNew`, `ValidateOrUpgrade`, `ImportLegacy` | Caminho absoluto do banco e, na importação, origem | Arquivos locais, SQLite, erro de I/O, versão ou integridade |
| CRUD de posições | Services · `CoinAppService.InsertCoin`, `GetAllCoins`, `GetCoinById`, `UpdateCoin`, `DeleteCoin` | `Coin`, ID interno, lista ou resultado de gravação | `CoinORM` e `WalletDatabase`. Validação de símbolo, quantidades, capital e registro ausente |
| Avaliação e distribuição | Services · `PortfolioService.Load`, `IsCurrent`, `Reassess` | Carteira local → `PortfolioSnapshot` com totais, posições, pesos, erros de histórico e qualidade das cotações | `CoinAppService`, `MarketQuoteService`, histórico opcional. Campos financeiros anuláveis e revisão obsoleta |
| Atualização e cache | Services · `PortfolioService.RefreshAsync`, `MarketQuoteService.ReadCached` | Snapshot ou símbolos e `CancellationToken` → avaliação e referência de mercado | Cache SQLite, `HttpClient` com redirecionamento desabilitado. Estados atualizado, parcial, falhou, ocupado e cancelamento. Use a avaliação mais recente e valide sua revisão antes de exibi-la |
| Ciclo automático | Desktop/Infra/Services · `PortfolioViewModel.UsePreferences`, `LocalSettingsStore.Update`, `PortfolioService.RefreshAsync` | Habilitação e intervalo de 5, 15 ou 30 minutos → atualização única na instância | Revisão da carteira impede publicar resultados superados. `ReadCached` atende ao fluxo offline |
| Simuladores | Domain · `ContributionSimulator.AfterPurchase` e `ForTargetAverage`, `PositionSimulator.FutureValue`, `QuoteForProfit`, `QuoteForReturn` e `BreakEven`, `SaleSimulator.ByQuantity` e `ByPercentage`, `PortfolioSimulator.WithGeneralChange` e `WithAssetPrices` | Posição manual ou `PortfolioSnapshot.GetSimulationPositions`, preços e percentuais → `SimulationResult<T>` | Cálculo local puro. Estados válido, entrada inválida, impossível, limite de precisão e indisponibilidade por campo |
| Metas | Services · `FinancialGoalService.Create`, `Get`, `GetAll`, `Update`, `Delete` e `Evaluate` | `GoalDraft`, ID ou snapshot → definições e avaliações | `GoalStore`, SQLite e cotação já disponível. Estados de progresso, falta de dados e vínculo excluído |
| Histórico | Services · `PortfolioHistoryService.GetSeries`, `GetLatest`, `GetDetails`, `GetPositionSeries`, `GetAssetSeries` e `Clear` | ID da posição ou data, símbolo ou intervalo → séries tipadas e detalhe. Exclusão recebe autorização explícita | `HistoryStore` e `LocalSettingsStore`. Cobertura completa, parcial, vazia, indisponível e indicação de cotação desatualizada |
| Backup e restauração | Infra · `WalletDatabase.CreateBackup` e `RestoreBackup` | Caminho absoluto para arquivo isolado | Validação SQLite e I/O. Recarregue a carteira após restaurar |
| XLSX e CSV | Services · `PortfolioExporter.Export` | Caminho absoluto e snapshot validado. O XLSX preserva valores além da precisão do Excel como texto e o CSV usa UTF‑8 com BOM e números invariantes | Open XML SDK no XLSX, escrita atômica. Erros de extensão, destino existente, permissão e I/O |
| Configurações e diagnóstico | Infra/Services · `LocalSettingsStore`, `LocalDiagnosticLog.TryWrite`, `OperationFailure.FromException` | Preferências, evento e exceção → estado ou causa classificada | JSON versionado, log local sem mensagens de exceção, dados da carteira ou credenciais |

## Carteira WPF

`MainViewModel` seleciona uma das cinco páginas e o `ContentControl` resolve a View por `DataTemplate`. O menu lateral mede 180 DIPs expandido e 64 DIPs recolhido. As opções de Configurações integram os estados de seleção nativos da automação do Windows.

`PortfolioViewModel.InitializeAsync` publica a avaliação local com as cotações do cache antes da atualização assíncrona de mercado. Uma avaliação vigente alimenta os quatro totais, a tabela, a distribuição, os estados das cotações e a exportação. O cálculo de distribuição usa os valores do núcleo e consolida apenas identidades de mercado resolvidas. `PortfolioService` aplica a preferência de histórico existente no fluxo de avaliações.

O painel usa toda a largura de conteúdo. O DataGrid de 12 colunas ordena os valores originais, permite redimensionamento de colunas e usa rolagem própria. A distribuição fica compacta e pode ser recolhida. `PositionEditorViewModel` mantém quantidade e capital como referência, calcula o terceiro campo pelo núcleo e utiliza a avaliação de mercado como auxílio opcional. Os diálogos chamam os contratos existentes de posições e exportação.

Os dicionários Fluent nativos são combinados com as paletas semânticas do Desktop. Os estilos compartilhados cobrem controles de entrada, botões, tabelas e cabeçalhos, cartões, menus, tooltips e estados de carregamento e erro. A barra usa `WindowChrome` e `SystemCommands`. O mínimo é **680 × 360 DIPs**. Os cartões da Carteira passam para duas colunas em larguras menores e a janela declara consciência de DPI por monitor.

A arte oficial fica em `CryptoInvestmentManagement.Desktop/Assets/Branding`. O `CIM.ico` é incorporado ao executável por `ApplicationIcon` e define o `Window.Icon` da janela. A barra de título usa `png/CIM-32.png` e a seção Sobre usa `png/CIM-128.png` nos dois temas. Os arquivos de divulgação ficam disponíveis no repositório para documentação e empacotamento.

O JSON v1 aceita os arquivos anteriores, com **Dark**, **en-US** e menu expandido como valores iniciais. `LocalSettingsStore.Update` aplica alterações parciais sob o bloqueio da gravação atômica. As traduções RESX mudam durante a execução e a formatação usa USD em ambas as culturas.

O Desktop usa CommunityToolkit.Mvvm e LiveCharts2. O identificador de destino é `net10.0-windows10.0.19041.0`, que seleciona a variante moderna das dependências do LiveCharts2. A janela de validação de rosca e linha usa dados sintéticos e está disponível em Debug com armazenamento temporário explícito. [Fluent nativo no WPF](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/controls/styles-and-templates) · [CommunityToolkit.Mvvm](https://www.nuget.org/packages/CommunityToolkit.Mvvm/8.4.2) · [LiveCharts2 para WPF](https://www.nuget.org/packages/LiveChartsCore.SkiaSharpView.WPF/2.2.0)

## Simuladores, metas, histórico e manutenção no WPF

`MainViewModel` mantém as páginas e a composição dos serviços durante a navegação. O instantâneo vigente de Carteira alimenta os seletores de posição, a projeção consolidada e a avaliação das metas. `SimulatorsViewModel` interpreta decimais na cultura em uso e encaminha as sete ferramentas ao Domain. As projeções mantêm posições sem identidade resolvida em entradas individuais. Uma cotação disponível pode preencher um campo aplicável por ação explícita.

`GoalsViewModel` usa `FinancialGoalService` e preserva a identificação de cada meta. Alterações do patrimônio-alvo legado passam pela sincronização transacional do núcleo. A edição permite manter o vínculo histórico de uma meta com uma posição já excluída. O progresso exibido usa os campos bruto e visual da avaliação.

Os simuladores dispõem entradas e resultados lado a lado quando a largura permite. Metas distribui os cartões em até três colunas e Histórico amplia o gráfico e dispõe as tabelas lado a lado em janelas largas. As três páginas se reorganizam verticalmente em janelas estreitas.

`HistoryViewModel` consulta `PortfolioHistoryService` em segundo plano. A série pode ser filtrada por janela de datas, carteira, ativo ou posição. O gráfico exibe uma métrica por vez, com unidade explícita e lacunas em dias sem registros ou valores. Os detalhes mantêm a data civil e o horário da avaliação registrados na origem. [LiveCharts2 e lacunas em séries](https://www.livecharts.dev/docs/wpf/2.0.0-rc2/CartesianChart.Line%20series%20properties)

Configurações grava a preferência de histórico no arquivo compartilhado. A exclusão do histórico exige confirmação e usa `PortfolioHistoryService.Clear`. O backup valida a cópia temporária antes da promoção, com sobrescrita autorizada para o destino escolhido. A restauração valida o backup, exige confirmação, cancela a atualização de mercado em andamento e invalida a avaliação anterior. Carteira, Metas e Histórico recarregam os dados após a confirmação da operação do núcleo.

~~~powershell
$validationRoot = [IO.Directory]::CreateTempSubdirectory('CIM-Desktop-Validation-').FullName
dotnet run --project CryptoInvestmentManagement.Desktop -c Debug -- --validation-root $validationRoot --validate-charts
~~~

No primeiro uso do caminho de validação, escolha criar uma carteira vazia para abrir o painel e a janela de gráficos sintéticos.

## Compilação e verificações

No SDK .NET 10 já disponível e em uma pasta temporária para artefatos:

~~~powershell
dotnet restore CryptoInvestmentManagement.Desktop.slnf -p:NuGetAuditMode=all
dotnet build CryptoInvestmentManagement.Desktop.slnf -c Debug
dotnet build CryptoInvestmentManagement.Desktop.slnf -c Release
dotnet test CryptoInvestmentManagement.Tests -c Debug --collect "XPlat Code Coverage"
dotnet test CryptoInvestmentManagement.Tests -c Release
dotnet test CryptoInvestmentManagement.Desktop.Tests -c Release
dotnet package list --project CryptoInvestmentManagement.Desktop.slnf --include-transitive --vulnerable
pwsh -File scripts/Build-Release.ps1 -InnoCompiler ISCC.exe
~~~

A suíte usa dados fictícios, pastas temporárias, relógios controlados e respostas HTTP simuladas. Uma verificação real da Binance deve ser separada da suíte. Para medir primeiro carregamento local, suspenda a resposta HTTP ou execute os serviços com transporte sintético.

## Distribuição e licenciamento

A publicação Windows x64 do WPF inclui o runtime desktop. `Version.props` define a versão do produto e o nível de correção do runtime. O script de empacotamento verifica os dois pacotes de runtime, gera o instalador e o ZIP, e inclui as licenças e avisos aplicáveis. [Empacotamento](PACKAGING.md) · [Avisos de terceiros](../THIRD-PARTY-NOTICES.txt) · [Licenças .NET](https://github.com/dotnet/core/blob/main/license-information.md)

O instalador registra o produto por usuário e mantém os binários fora de `LocalPaths.Root`. A desinstalação padrão e a silenciosa preservam os dados. A opção interativa completa exige duas decisões explícitas e verifica se o caminho é regular, se o aplicativo está fechado e se o conteúdo pode ser removido. A verificação recusa caminhos redirecionados e arquivos bloqueados. O instalador mantém a carteira sob responsabilidade do aplicativo.

O acesso público permite consultar os endpoints documentados. Os termos da Binance descrevem uso pessoal não comercial e uso interno nas condições do contrato consultado. A distribuição pública do aplicativo, inclusive em um eventual modelo comercial, a exportação local das cotações e a redistribuição de dados de mercado exigem confirmação sobre as condições aplicáveis. [Termos Spot](https://developers.binance.com/en/docs/products/spot/PROD-TERMS-OF-USE) · [Termos globais consultados](https://bin.bnbstatic.com/static/cms/cg08ou2ak0tn7mcplvfg/file/ba68c39023fe6c69d304cce43e2dfd2bdce6e0eebef312e7fbcfecf8a2e6d653.pdf)
