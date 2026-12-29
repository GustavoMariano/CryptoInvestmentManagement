# Instruções do repositório

## Armazenamento SQLite

- Mantenha um banco operacional por instalação e perfil de usuário.
- Debug e Release usam o mesmo armazenamento quando executados no mesmo perfil e na mesma instalação ou identidade de aplicativo.
- Bancos pessoais e arquivos auxiliares do SQLite ficam fora do Git e dos pacotes de distribuição.
- Execute testes com bancos temporários isolados e exclusivamente com dados sintéticos.
- Mantenha backups e caches separados do banco operacional. Backups servem à recuperação e caches podem ser reconstruídos.

## Importação de posições

- Processe cada CSV Binance de forma independente. Calcule os totais somente com as movimentações do arquivo selecionado, sem consultar importações anteriores nem acumular posições do CIM.
- Adicione ativos novos, substitua valores dos ativos encontrados, remova posições com saldo comprovadamente zero e preserve ativos ausentes do CSV. Grave custo desconhecido como `NULL`.
- Permita importar o mesmo CSV após qualquer edição ou exclusão da carteira. Uma posição que já tenha os mesmos valores pode permanecer intacta.
- Valide o backup obrigatório antes de gravar, aplique as mudanças em uma única transação e preserve as cotações manuais e o histórico patrimonial.
- A carteira SQLite v8 armazena os indicadores e a procedência do custo por posição. Identifique estimativas e mantenha custo parcial separado do capital total. A atualização de cotações atuais não altera o custo.
- Restaure backups SQLite v4 a v8 no schema corrente. Preserve posições, IDs, metas, histórico patrimonial e cotações manuais. As tabelas de importação legadas ficam somente no arquivo original do backup.

## Arquitetura e avaliação

- Domain concentra os cálculos em decimal. Infra gerencia SQLite v8, cache e preferências. Services coordena os casos de uso compartilhados pelas interfaces WPF e MAUI.
- Na participação no capital, use a soma dos capitais conhecidos, incluindo estimativas. Sinalize cobertura parcial quando houver custos desconhecidos e omita a participação quando a base for zero ou indisponível. Subtotais de custo de uma posição com capital desconhecido não entram nessa base.
- Patrimônio e distribuição dependem da cotação. Lucro e rentabilidade usam o conjunto com custo e cotação comparáveis. Preserve os avisos de cobertura e estimativa.
- Valide os fluxos em bases descartáveis. Registre separadamente testes, compilação e homologação em execução, incluindo plataforma, configuração e idioma efetivamente verificados.
