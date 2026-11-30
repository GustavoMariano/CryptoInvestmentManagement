# Privacy and market data · Privacidade e cotações

## English

CIM has no login, product backend, telemetry or cloud synchronization. The SQLite wallet, goals, history, preferences, local logs, quote cache and internal backups remain on your device. The application writes exports and external backups to paths you select.

CIM sends HTTPS requests directly to Binance Spot for its public market catalog and price list. These requests have no API key or investor account and contain no wallet positions, quantities, targets or amounts. Binance and the network infrastructure may receive connection metadata such as your IP address and request timing. Local data and cached quotes remain available offline when present.

The professional profile link in About opens the default browser only when you select it. LinkedIn applies its own privacy terms to that visit.

## Português brasileiro

O CIM funciona sem login, servidor próprio, telemetria ou sincronização em nuvem. A carteira SQLite, metas, histórico, preferências, logs, cache de cotações e backups internos ficam no dispositivo. O aplicativo grava exportações e backups externos nos caminhos escolhidos por você.

O CIM consulta diretamente, por HTTPS, o catálogo e a lista pública de preços da Binance Spot. As requisições são feitas sem chave de API ou conta de investidor e omitem posições, quantidades, metas e valores financeiros. A Binance e a infraestrutura de rede podem receber dados técnicos de conexão, como endereço IP e horários. Os dados locais e as cotações já em cache ficam disponíveis offline.

O link do perfil profissional na seção Sobre abre o navegador padrão quando você o seleciona. O LinkedIn aplica sua própria política de privacidade à visita.

## Public distribution · Distribuição pública

The client calls `/api/v3/exchangeInfo` and `/api/v3/ticker/price` on `data-api.binance.vision`. The market catalog and quotes are fetched in batches. The client resolves supported USD prices and converts eligible USDT pairs using its USD reference methodology. It keeps a local cache and exports only on a local user action. There is no redistribution server or automatic market-data feed operated by CIM.

The Spot documentation refers readers to the Binance terms. Clause 27 of the reviewed ADGM terms limits its Binance IP grant to uses necessary for personal non-commercial or internal business access to the services, with trademarks excluded. Confirm which terms apply in the distribution jurisdictions. Seek written confirmation covering the intended distribution model, including any commercial use, local cache and conversion, user-controlled XLSX/CSV exports, attribution, and onward sharing of quote-derived data. Public endpoint access alone leaves these questions open. Public release remains blocked while the applicable terms are unresolved. [Binance market-data endpoints](https://developers.binance.com/en/docs/products/spot/faqs/market_data_only) · [Binance Spot product terms](https://developers.binance.com/en/docs/products/spot/PROD-TERMS-OF-USE) · [ADGM terms, clause 27](https://bin.bnbstatic.com/static/cms/cg08ou2ak0tn7mcplvfg/file/ba68c39023fe6c69d304cce43e2dfd2bdce6e0eebef312e7fbcfecf8a2e6d653.pdf#page=47)
