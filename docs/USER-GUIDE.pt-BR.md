# Guia do usuário do CIM

[English](USER-GUIDE.md)

CIM — Crypto Investment Management é um software desktop para gerenciamento e acompanhamento de carteiras de criptomoedas, desenvolvido para proporcionar precisão financeira, simplicidade, privacidade e controle sobre os investimentos.

## Instalação e primeira execução

Use uma versão com suporte do Windows x64, a partir da build 19041. O pacote inclui o runtime desktop do .NET. Confira o SHA-256 fornecido, selecione o idioma e o diretório e escolha se deseja um atalho na área de trabalho. O CIM também fica no menu Iniciar. Para usar o ZIP, extraia a pasta e abra `CryptoInvestmentManagement.Desktop.exe`. Os dois pacotes usam a mesma carteira local do usuário.

Na primeira execução, escolha criar uma carteira vazia, importar um banco legado do CIM ou restaurar um backup. Se houver várias cópias, selecione o arquivo que você realmente usava. O CIM mantém a origem escolhida separada da carteira de trabalho. Se a carteira atual falhar na validação, use a recuperação e preserve o arquivo original até concluir o procedimento.

## Carteira e cotações

Cadastre as posições manualmente. Informe o símbolo e use uma das modalidades **Quantidade e valor investido**, **Quantidade e preço médio** ou **Valor investido e preço médio**. O CIM calcula o terceiro campo. Use as ações da linha para editar ou excluir a posição. Uma exclusão exige confirmação. O mesmo ativo pode ter posições distintas.

O painel mostra capital investido, valor atual, lucro ou prejuízo e retorno. A distribuição mostra a participação dos ativos e a tabela informa a situação das cotações. Verifique a data e a cobertura das cotações. Um total parcial considera as posições com valores disponíveis.

A coluna **Participação no Capital** usa a soma dos capitais conhecidos, incluindo estimativas. Se houver custos desconhecidos, a carteira indica cobertura parcial e mantém o percentual das posições com custo conhecido. Quando a soma é zero ou indisponível, a participação fica em branco.

Use **Importar CSV Binance** para calcular as posições a partir de uma exportação. O CIM valida um backup antes de gravar. Uma nova importação substitui os totais dos ativos encontrados, preserva os ativos ausentes e remove posições com saldo comprovadamente encerrado. Custos desconhecidos ficam sem valor e podem ser preenchidos na edição da posição.

![Carteira com posições sintéticas no tema claro](screenshots/portfolio-light.png)

As cotações e os valores monetários são em USD. A indicação de cotação atual corresponde a uma avaliação recente bem-sucedida. Uma cotação em cache pode ser usada offline, com indicação quando estiver desatualizada. Uma cotação indisponível significa ausência de valor. Você pode atualizar manualmente ou configurar a atualização automática. Os dados locais e a exportação ficam disponíveis offline.

## Simuladores e metas

Escolha uma posição ou preencha os dados manualmente. Use **Calcular** para avaliar as entradas e **Limpar** para recomeçar. Os sete simuladores são novo preço médio após aporte, aporte necessário, valorização futura, meta de lucro, venda parcial, projeção da carteira e ponto de equilíbrio. São cenários hipotéticos sem taxas ou impostos e sem execução de operações reais.

As nove metas acompanham valor, lucro ou retorno da carteira, quantidade, preço médio ou cotação do ativo e valor, lucro ou retorno da posição. Em Metas, adicione, edite, filtre ou exclua uma meta. Consulte o estado, qualidade, progresso e distância. A avaliação pode ficar indisponível quando faltar uma cotação ou a posição vinculada.

[Ver uma projeção](screenshots/simulator.png) · [Ver a página de metas](screenshots/goals.png)

## Histórico, exportação e configurações

Habilite o histórico nas Configurações para registrar avaliações futuras. Filtre o Histórico por período, carteira, ativo ou posição e selecione um registro para ver detalhes. As séries mostram apenas avaliações efetivamente registradas e preservam lacunas. Desabilitar mantém os registros anteriores. A limpeza exige confirmação.

[Ver o gráfico do histórico](screenshots/history.png)

Na Carteira, use **Exportar** para gravar XLSX ou CSV. Em Configurações é possível trocar tema e idioma, ajustar a navegação, a atualização automática e o histórico. **Criar backup** grava uma cópia no destino escolhido. **Restaurar backup** substitui a carteira em uso após validar a cópia e obter sua confirmação. Mantenha um backup independente dos dados que deseja preservar.

## Atualização e desinstalação

Feche o CIM antes de executar um instalador mais recente e reutilize o diretório de instalação. Os dados ficam em `%LocalAppData%\CryptoInvestmentManagement`. O programa usa `%LocalAppData%\Programs\CIM` por padrão.

Abra **Aplicativos instalados** no Windows. A desinstalação padrão e a silenciosa removem os componentes do programa e preservam os dados. Na desinstalação interativa, a opção **Desinstalação completa — Remover todos os dados locais do aplicativo** vem desmarcada e exige confirmação adicional. Ela remove a carteira SQLite, as metas, o histórico, os backups internos, as configurações, o cache e os logs. A reinstalação abre o fluxo de primeira execução. Backups independentes e exportações mantidos fora do armazenamento do CIM permanecem nos destinos escolhidos.

## Solução de problemas

- Se a cotação estiver indisponível, verifique a conexão e a data do cache. A carteira permanece no dispositivo.
- Se uma atualização detectar o aplicativo em uso, feche o CIM normalmente e tente novamente após a operação.
- Se a desinstalação completa falhar, feche programas com arquivos abertos e confira permissões e redirecionamentos. A mensagem de falha indica que a exclusão ficou incompleta.
- Se a carteira falhar ao abrir, use a recuperação para validar uma cópia separada. Preserve os arquivos originais.

O CIM acompanha posições registradas manualmente em USD. Ele funciona sem contas de corretoras e sem realizar compras ou vendas reais. As simulações não fazem previsões de mercado. [Privacidade e cotações](PRIVACY.md)

## Autoria e desenvolvimento

Idealizado e desenvolvido por Gustavo Mariano, com o auxílio de inteligência artificial no desenvolvimento de software, utilizando OpenAI Codex. [Gustavo Mariano no LinkedIn](https://www.linkedin.com/in/gustavo-mariano/)
