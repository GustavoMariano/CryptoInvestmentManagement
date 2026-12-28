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
- A carteira SQLite v7 não armazena histórico de importações. A migração cria e valida um backup antes de excluir as tabelas legadas em uma transação.
- Restaure backups SQLite v4, v5, v6 e v7 no schema corrente. Preserve posições, IDs, metas, histórico patrimonial e cotações manuais. As tabelas de importação legadas ficam somente no arquivo original do backup.
