# Rebuilding Ollama Monitrius

Ollama Monitrius is open-source software licensed under the MIT License. Third-party components remain subject to their respective licenses.

This document describes how to rebuild the application and its hardware monitoring library from source.

## 1. Requirements

- Windows x64

- .NET 10 SDK

- Git

- PowerShell

- Internet access for restoring NuGet dependencies

## 2. Corresponding source materials

The binary release is to be accompanied by the following third-party source archives:

| Component | Version | Source archive |

|---|---|---|

| LibreHardwareMonitor | 0.9.6 | LibreHardwareMonitor-0.9.6-source.zip |

| PawnIO.Modules | 0.2.2 | PawnIO.Modules-0.2.2-source.zip |

Upstream source revisions:

- LibreHardwareMonitor: https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/3d331e3370efb858411f19511373eff65a218701

- PawnIO.Modules: https://github.com/namazso/PawnIO.Modules/tree/0.2.2

All 12 embedded PawnIO binary modules in the audited LibreHardwareMonitor source revision were verified against the official PawnIO.Modules 0.2.2 release using SHA-256.

The original upstream resource README refers to version 0.1.6. Binary verification established that the embedded modules match release 0.2.2.

## 3. Prepare the source directories

Extract or clone the Ollama Monitrius source corresponding to the release version.

Extract the supplied LibreHardwareMonitor source archive into a sibling directory.

The following directory layout is used in this example:

```text

workspace/
  ollama-monitrius/
    OllamaMonitor/
    OllamaMonitor.Proxy/
  LibreHardwareMonitor-0.9.6/
    LibreHardwareMonitorLib/
```

## 4. Build LibreHardwareMonitor

From the workspace directory, run:

```powershell

dotnet build ".\LibreHardwareMonitor-0.9.6\LibreHardwareMonitorLib\LibreHardwareMonitorLib.csproj" -c Release -f net10.0 -p:Platform=x64 -p:PlatformTarget=x64
```

An explicit x64 architecture is required for architecture-specific Windows API bindings.

## 5. Reference the locally built library

Open:

```text

ollama-monitrius/OllamaMonitor.Proxy/OllamaMonitor.Proxy.csproj
```

Replace:

```xml

<PackageReference Include="LibreHardwareMonitorLib" Version="0.9.6" />
```

With:

```xml

<ProjectReference Include="..\..\LibreHardwareMonitor-0.9.6\LibreHardwareMonitorLib\LibreHardwareMonitorLib.csproj" />
```

Preserve all other project settings and dependencies.

## 6. Build Ollama Monitrius

```powershell

dotnet build ".\ollama-monitrius\OllamaMonitor\OllamaMonitor.csproj" -c Release -p:Platform=x64 -p:PlatformTarget=x64
```

## 7. Publish self-contained executables

```powershell

dotnet publish ".\ollama-monitrius\OllamaMonitor\OllamaMonitor.csproj" -c Release -r win-x64 --self-contained true -p:Platform=x64 -p:PlatformTarget=x64 -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false -p:DebugType=None -p:DebugSymbols=false -o ".\publish"
```

Publish the standalone proxy separately:

```powershell
dotnet publish ".\ollama-monitrius\OllamaMonitor.Proxy\OllamaMonitor.Proxy.csproj" -c Release -r win-x64 --self-contained true -p:Platform=x64 -p:PlatformTarget=x64 -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false -p:DebugType=None -p:DebugSymbols=false -o ".\publish-proxy"
```

Copy OllamaMonitrius.Proxy.exe from publish-proxy into the publish directory alongside OllamaMonitrius.exe. Both executables must remain in the same directory.

This build and publication approach was tested successfully on the developer's Windows x64 system using the original embedded PawnIO modules.

## 8. Building PawnIO modules

The supplied PawnIO.Modules 0.2.2 source archive includes:

- Pawn module source files.

- Required include files.

- Compiler packages.

- The upstream CI build workflow.

- The LGPL-2.1 license.

The original upstream CI environment uses Oracle Linux 9 and the supplied x86-64 Pawn compiler RPM package.

From the extracted PawnIO.Modules source directory, the upstream compilation procedure is:

```bash
dnf install -yq _pawn/pawn-*.x86_64.rpm
```

```bash
for f in ./*.p; do
  [ -f "$f" ] && pawncc "$f" '-iinclude' '-C64' '-;+' '-(+' '-p'
done
```

This procedure generates AMX files. It does not generate production-signed BIN modules. The commands reproduce the upstream CI procedure; module compilation has not been independently tested by the Ollama Monitrius developer.

## 9. Modifying and replacing PawnIO modules

LibreHardwareMonitor embeds PawnIO modules as resources located in:

```text
LibreHardwareMonitorLib/Resources/PawnIo/
```

Compatible module binaries can be substituted for the corresponding resources before rebuilding LibreHardwareMonitor and Ollama Monitrius using the preceding instructions.

PawnIO module compilation, signing, and driver compatibility are separate from the .NET application build. Do not assume that renaming an AMX file to BIN makes it compatible with the production driver.

The official PawnIO driver may reject unsigned or modified modules. Production signing is controlled by the upstream PawnIO project.

For module development and supported testing environments, consult the official PawnIO documentation:

https://github.com/namazso/PawnIO/wiki

Rebuilding and running Ollama Monitrius with the original signed modules has been tested. Compilation, replacement, and execution of independently modified PawnIO modules have not been independently verified.

Ordinary users should not disable Windows security protections to run Ollama Monitrius.

## 10. License rights

Nothing in the Ollama Monitrius license is intended to restrict rights granted by the licenses of its third-party components.

Users may modify and rebuild the application and its LGPL-covered components in accordance with their applicable licenses. Modification of the combined work for the user's own use and reverse engineering for debugging such modifications are permitted.

Preserve applicable copyright notices, license texts, and corresponding-source materials when redistributing modified or unmodified builds.

See LICENSE, THIRD_PARTY_NOTICES.md, and the original license files in the licenses directory for further information.
