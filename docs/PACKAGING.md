# Windows x64 packaging

Use PowerShell 7, .NET SDK 10.0.404 and the non-commercial edition of Inno Setup 6.7.4 for the internal candidate. The compiler may be installed in its documented portable mode in a temporary folder. [Inno Setup 6.7.4](https://github.com/jrsoftware/issrc/releases/tag/is-6_7_4) · [Portable mode](https://jrsoftware.org/inno-setup/documentation/topic_technotes.htm) · [.NET 10.0.15](https://github.com/dotnet/core/blob/main/release-notes/10.0/10.0.15/10.0.15.md)

```powershell
pwsh -File scripts/Build-Release.ps1 -Dotnet dotnet -InnoCompiler ISCC.exe
```

`Version.props` supplies the desktop product, assembly, file and informational versions. The installer and artifact names use the same properties. Rebuild the application when the included .NET desktop runtime receives a security update. The script checks the version of both runtime packs.

Build-Release publishes WPF to a fresh staging directory, verifies the runtime and contents, adds third-party notices and user guides, compiles the installer and writes the ZIP and checksums. Build-Installer compiles an existing, version-matched publication. The ZIP and installer share the same data location.

The installer uses a stable per-user identity. It stages each reinstall or upgrade in a separate application directory and changes the shortcuts when installation succeeds. Inno Setup retains ownership of the installed files from prior runs and removes its recorded files during uninstall. A failed or canceled update leaves the previous payload available. Close CIM before maintenance. The installer does not forcibly terminate it.

A test installer can be compiled from the same `installer/CIM.iss` with the compile-time `FixtureRoot` pointing to a dedicated temporary test directory. It uses a different installation ID and creates test shortcuts under that directory. The shipping scripts never set `FixtureRoot`. Use synthetic data and a disposable Windows profile or VM for end-to-end tests of the shipping installer.

The internal packages are unsigned. Windows SmartScreen may show a warning. Verify the SHA-256 hashes and follow local deployment policies. The Windows SDK terms and REDIST list apply to the WinRT projection. The Windows .NET Library license places conditions on external distribution, including equivalent protective terms for external end users and distributors. The product owner still needs to approve those terms for both installer and ZIP distribution, select the CIM source-code license and resolve the Binance terms. [Windows SDK REDIST list](https://learn.microsoft.com/en-us/legal/windows-sdk/redist#microsoftwindowssdknetref) · [.NET Library license](https://dotnet.microsoft.com/en-us/dotnet_library_license.htm)
