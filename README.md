# CIM — Crypto Investment Management

<img src="CryptoInvestmentManagement.Desktop/Assets/Branding/branding/CIM-lockup-dark.png" width="360" alt="CIM — Crypto Investment Management">

CIM is a free Windows desktop app for tracking a personal cryptocurrency portfolio in USD. You enter positions manually. The app stores the portfolio on your device and fetches market quotes from Binance Spot.

[Guia em português brasileiro](docs/USER-GUIDE.pt-BR.md) · [English guide](docs/USER-GUIDE.md) · [Release notes](docs/RELEASE-NOTES.md)

<img src="docs/screenshots/portfolio-dark.png" width="48%" alt="CIM portfolio dashboard in the dark theme">
<img src="docs/screenshots/portfolio-light.png" width="48%" alt="CIM portfolio dashboard in the light theme">

## Features

- Portfolio dashboard, asset allocation, position editing and cached quote status.
- Seven simulators, nine goal types and optional daily portfolio history.
- XLSX and CSV export, SQLite backup and restore, and offline access to local data.
- Light and dark themes in English and Brazilian Portuguese.

See the [simulator](docs/screenshots/simulator.png), [goals](docs/screenshots/goals.png) and [history](docs/screenshots/history.png) screens with synthetic data. The standard and silent uninstall keep your data. The interactive complete uninstall requires opting in and confirming separately.

## Build and package

The Windows x64 package includes .NET Desktop Runtime. Use a supported x64 Windows release at or above build 19041. To build, use the .NET 10 SDK. Packaging also requires PowerShell 7 and Inno Setup 6.7.4.

```powershell
dotnet restore CryptoInvestmentManagement.sln -p:NuGetAuditMode=all
dotnet build CryptoInvestmentManagement.sln -c Release --no-restore
dotnet test CryptoInvestmentManagement.sln -c Release --no-build
pwsh -File scripts/Build-Release.ps1 -InnoCompiler ISCC.exe
```

The release script creates an installer, an application ZIP and SHA-256 checksums under `artifacts/release/`. Supply `-Dotnet` or `-InnoCompiler` with an explicit executable path to use a local toolchain. [Packaging and validation](docs/PACKAGING.md)

## Architecture and privacy

The WPF front end uses CommunityToolkit.Mvvm and LiveCharts2. Domain and Services hold the calculations and application workflows. Infra manages the versioned SQLite database, quote cache, settings and local logs. WinForms is a legacy project retained in the solution. The package ships the WPF app.

Program files use `%LocalAppData%\Programs\CIM` by default. Wallet data uses `%LocalAppData%\CryptoInvestmentManagement`. [Architecture](docs/ARQUITETURA.md) · [Privacy](docs/PRIVACY.md) · [Third-party notices](THIRD-PARTY-NOTICES.txt)

**Release status.** 2.0.0-rc.1 is an internal candidate. Public distribution awaits confirmation of applicable Binance market-data terms and approval by the product owner. The CIM source-code license remains undecided.
