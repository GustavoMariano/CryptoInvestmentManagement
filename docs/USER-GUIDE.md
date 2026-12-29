# CIM user guide

[Português brasileiro](USER-GUIDE.pt-BR.md)

CIM — Crypto Investment Management is a desktop application for managing and tracking cryptocurrency portfolios, designed to provide financial accuracy, simplicity, privacy, and control over investments.

## Install and open a wallet

Use a supported Windows x64 release at or above build 19041. The internal installer includes the .NET Desktop Runtime. Review the supplied SHA-256 checksums, choose a language, select the program folder, and choose whether to add a desktop shortcut. CIM appears in Start. You can also extract the ZIP and run `CryptoInvestmentManagement.Desktop.exe`. Both packages open the same local wallet for the current user.

On first run, choose to create an empty wallet, import an existing CIM database, or restore a backup. If multiple old copies exist, choose the one you actually used. CIM keeps the selected source separate from its working wallet. If the current wallet fails validation, use the recovery options and preserve the original file until recovery is complete.

## Portfolio and quotes

Add positions manually. Enter an asset symbol and choose Quantity + invested amount, Quantity + average price, or Invested amount + average price. CIM calculates the third value. Use the position row actions to edit it or delete it after confirmation. Repeated symbols can represent distinct positions.

The dashboard shows invested capital, current value, profit or loss, and return. It also shows asset allocation and the quote quality for each position. Confirm the quote timestamp and coverage before interpreting totals. Partial totals cover the positions with available values.

The **Invested (%)** column uses the sum of known capital, including estimates. When a cost is missing, the portfolio indicates partial coverage and still shows shares for positions with known cost. A zero or unavailable denominator leaves the percentage blank.

Use **Import Binance CSV** to calculate positions from an export. CIM validates a backup before writing changes. Each import replaces totals for assets in the file, preserves absent assets, and removes positions with a confirmed zero balance. Unknown costs remain blank and can be entered later in the position editor.

![Dark theme portfolio with synthetic positions](screenshots/portfolio-dark.png)

Market quotes are in USD. A current quote comes from a recent successful assessment. A cached quote can be used offline. A stale quote shows its age. Unavailable quotes have no monetary value and should not be read as zero. You can refresh manually or configure automatic refresh. Local entries and exports remain available offline.

## Simulators and goals

Choose a position or enter inputs manually. Use **Calculate** to evaluate inputs and **Reset** to start again. CIM offers a new average after contribution, required contribution for a target average, future value, target profit quote, partial sale, portfolio projection and break-even price. Simulations are hypothetical, exclude fees and taxes, and do not place trades or predict the market.

Goals can track total portfolio value, portfolio profit, portfolio return, asset quantity, asset average cost, asset quote, position value, position profit or position return. Open Goals to add, edit, filter or delete a goal. See the state, coverage, progress and distance. An unavailable or missing position may prevent assessment.

[See a projection](screenshots/simulator.png) · [See the goals page](screenshots/goals.png)

## History, export and settings

Enable history in Settings to record valuations going forward. Use History to filter by time period, portfolio, asset or position and select a recorded snapshot for details. The chart represents recorded evaluations. Days with missing data remain gaps. Disabling recording keeps previous records. Clearing history requires confirmation.

[See the history chart](screenshots/history.png)

Use **Export** on the Portfolio page to save XLSX or CSV. In Settings you can change the theme, language, navigation, auto-refresh interval and history preferences. Use **Create backup** to copy the wallet to a chosen destination and **Restore backup** to replace the current wallet with a validated copy. Keep an independent backup of data you want to preserve.

## Update and uninstall

Close CIM before running a newer installer. Reuse its installation directory. The installer keeps user data in `%LocalAppData%\CryptoInvestmentManagement`, separately from the default program folder `%LocalAppData%\Programs\CIM`.

Use Windows **Installed apps** to uninstall. Standard and silent uninstall remove the installed program and keep the local data. During an interactive uninstall you can select **Complete uninstall — Remove all local application data** and confirm separately. This deletes the managed SQLite wallet, goals, history, internal backups, cache, preferences and logs. A reinstall then opens first-run setup. An independent backup or export kept outside the CIM data folder stays in its chosen location.

## Troubleshooting

- If quotes are unavailable, check connectivity and review the cached quote date. The portfolio remains local.
- If an update reports that the app is running, close CIM normally and retry when the operation finishes.
- If a complete uninstall reports a failure, close programs that hold the data files and review redirects or permissions. The error indicates that deletion did not finish.
- If a wallet cannot open, use recovery to validate a separate backup. Preserve the original files.

CIM tracks manually entered positions in USD. It does not connect to exchange accounts or execute real purchases or sales. [Privacy and market data](PRIVACY.md)

## Authorship and development

Conceived and developed by Gustavo Mariano, with AI-assisted software development using OpenAI Codex. [Gustavo Mariano on LinkedIn](https://www.linkedin.com/in/gustavo-mariano/)
