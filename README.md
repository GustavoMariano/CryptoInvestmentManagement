# CIM — Crypto Investment Management

<img src="CryptoInvestmentManagement.Desktop/Assets/Branding/branding/CIM-lockup-dark.png" width="360" alt="CIM — Crypto Investment Management">

CIM — Crypto Investment Management manages cryptocurrency portfolios on Windows and Android. Enter positions manually or import a Binance CSV. The app stores positions on your device, shows values in USD, and fetches market quotes from Binance Spot.

[Guia em português brasileiro](docs/USER-GUIDE.pt-BR.md) · [English guide](docs/USER-GUIDE.md) · [Release notes](docs/RELEASE-NOTES.md)

<img src="docs/screenshots/portfolio-dark.png" width="48%" alt="CIM portfolio dashboard in the dark theme">
<img src="docs/screenshots/portfolio-light.png" width="48%" alt="CIM portfolio dashboard in the light theme">

## Features

- Portfolio dashboard, asset allocation, position editing and cached quote status.
- Independent Binance CSV imports with a validated backup before changes. Capital share uses known costs, including estimates, and identifies partial coverage when costs are missing.
- Seven simulators, nine goal types and optional daily portfolio history.
- XLSX and CSV export, SQLite backup and restore, and offline access to local data.
- Light and dark themes in English and Brazilian Portuguese.

See the [simulator](docs/screenshots/simulator.png), [goals](docs/screenshots/goals.png) and [history](docs/screenshots/history.png) screens with synthetic data. The standard and silent uninstall keep your data. The interactive complete uninstall requires opting in and confirming separately.

## Build and package

The Windows x64 package includes .NET Desktop Runtime. Use a supported x64 Windows release at or above build 19041. To build, use the .NET 10 SDK. Packaging also requires PowerShell 7 and Inno Setup 6.7.4.

```powershell
dotnet restore CryptoInvestmentManagement.Desktop.slnf -p:NuGetAuditMode=all
dotnet build CryptoInvestmentManagement.Desktop.slnf -c Release --no-restore
dotnet test CryptoInvestmentManagement.Desktop.slnf -c Release --no-build
pwsh -File scripts/Build-Release.ps1 -InnoCompiler ISCC.exe
```

The release script creates an installer, an application ZIP and SHA-256 checksums under `artifacts/release/`. Supply `-Dotnet` or `-InnoCompiler` with an explicit executable path to use a local toolchain. [Packaging and validation](docs/PACKAGING.md)

## Architecture and privacy

The MAUI mobile app uses a separate .NET 11 toolchain. The diagnostic build uses its own application ID and synthetic data. [Mobile build and architecture](docs/MOBILE-FOUNDATION.md) · [Run on Windows](docs/MOBILE-ANDROID.md)

The WPF and MAUI front ends share Domain and Services for calculations and application workflows. Infra manages SQLite v8, quote cache, settings and local logs. Wallet backups from v4 to v8 can be restored into the current schema. In Visual Studio 2022 version 17.11 or later, use the shared **CIM Desktop** launch profile to run the WPF project under `1 - UI`.

Program files use `%LocalAppData%\Programs\CIM` by default. Wallet data uses `%LocalAppData%\CryptoInvestmentManagement`. [Architecture](docs/ARQUITETURA.md) · [Privacy](docs/PRIVACY.md) · [Third-party notices](THIRD-PARTY-NOTICES.txt)

## Authorship and development

Conceived and developed by Gustavo Mariano, with AI-assisted software development using OpenAI Codex. [Gustavo Mariano on LinkedIn](https://www.linkedin.com/in/gustavo-mariano/)

**Release status.** 2.0.0-rc.1 is an internal candidate. The commercial and distribution models and the product license remain undecided. Public distribution awaits confirmation of applicable Binance market-data terms and approval by the product owner.
