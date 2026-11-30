# Windows x64 packaging

Use PowerShell 7, .NET SDK 10.0.404 and Inno Setup 6.7.4. The internal validation build uses the available compiler in portable mode. [Inno Setup 6.7.4](https://github.com/jrsoftware/issrc/releases/tag/is-6_7_4) · [Portable mode](https://jrsoftware.org/inno-setup/documentation/topic_technotes.htm) · [.NET 10.0.15](https://github.com/dotnet/core/blob/main/release-notes/10.0/10.0.15/10.0.15.md)

```powershell
pwsh -File scripts/Build-Release.ps1 -Dotnet dotnet -InnoCompiler ISCC.exe
```

`Version.props` supplies the desktop product, assembly, file and informational versions. The installer and artifact names use the same properties. Rebuild the application when the included .NET desktop runtime receives a security update. The script checks the version of both runtime packs.

Build-Release publishes WPF to a fresh staging directory, verifies the runtime and contents, adds third-party notices and user guides, compiles the installer and writes the ZIP and checksums. Build-Installer compiles an existing, version-matched publication. The ZIP and installer share the same data location.

The installer uses a stable per-user identity. It stages each reinstall or upgrade in a separate application directory and changes the shortcuts when installation succeeds. Inno Setup retains ownership of the installed files from prior runs and removes its recorded files during uninstall. A failed or canceled update leaves the previous payload available. Close CIM before maintenance. The installer does not forcibly terminate it.

A test installer can be compiled from the same `installer/CIM.iss` with the compile-time `FixtureRoot` pointing to a dedicated temporary test directory. It uses a different installation ID and creates test shortcuts under that directory. The shipping scripts never set `FixtureRoot`. Use synthetic data and a disposable Windows profile or VM for end-to-end tests of the shipping installer.

The internal packages are unsigned. Windows SmartScreen may show a warning. The publisher field identifies Gustavo Mariano and is informational.

## Tool and redistribution terms

- **Inno Setup.** Its published license permits commercial use subject to its notice and redistribution conditions. The vendor requests purchases from qualifying commercial users, including the use of the IDE or compiler on CI, and describes purchase as expected when installers are ready for production. Its FAQ distinguishes this request from a strict requirement in the license and distinguishes deployment of a generated installer from use of the compiler. Confirm the applicable terms for the edition and intended production use before packaging a public release. [Inno Setup 6.7.4 license](https://github.com/jrsoftware/issrc/blob/is-6_7_4/license.txt) · [Vendor commercial licensing FAQ](https://jrsoftware.org/inno-setup/purchase)
- **Microsoft runtimes and projections.** The .NET SDK is a build tool. The Windows runtime and WPF binaries are bundled and subject to the Windows .NET Library terms. External distribution includes requirements on recipient terms. The Windows SDK REDIST list identifies the WinRT projection binaries that may be redistributed unmodified subject to the SDK terms. [Microsoft .NET licensing overview](https://github.com/dotnet/core/blob/main/license-information.md) · [.NET Library terms](https://dotnet.microsoft.com/en-us/dotnet_library_license.htm) · [Windows SDK REDIST](https://learn.microsoft.com/en-us/legal/windows-sdk/redist#microsoftwindowssdknetref)
- **Bundled libraries.** EF Core, Microsoft.Data.Sqlite, Microsoft.Extensions, CommunityToolkit.Mvvm, LiveCharts2, SkiaSharp's managed wrapper, Open XML SDK, OpenTK and GLWpfControl use MIT licenses. SQLite's engine is in the public domain and SQLitePCLRaw uses Apache 2.0. The native Skia, HarfBuzz and GLFW packages carry their own licenses or notices. Keep the supplied texts and attributions. The package's dependency inventory records the versions, upstream references and included notices. [Packaged license inventory sources](../THIRD-PARTY-NOTICES.txt) · [SQLite dedication](https://www.sqlite.org/copyright.html) · [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw)

The product owner still needs to choose the CIM commercial and distribution models and the product license, approve the external terms for the installer and ZIP, and confirm the Binance market-data permissions for the selected model. [Privacy and market-data terms](PRIVACY.md)
