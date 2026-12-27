# Third-party notices

**LGPL-2.1 notice:** Ollama Monitrius includes PawnIO.Modules 0.2.2 through LibreHardwareMonitorLib. These modules and their use are covered by the GNU Lesser General Public License, version 2.1. The license text is provided in `licenses/PawnIO-COPYING.txt`. Corresponding source materials and rebuilding instructions are provided with the binary release. See `REBUILD.md`.

Ollama Monitrius source code is MIT licensed. Bundled dependencies remain subject to their respective licenses. Preserve the original license and notice files in `licenses/` when redistributing binaries.

Dependency inventory from the Windows x64 publish audit:

| Component | Version | License / source |
| --- | --- | --- |
| LibreHardwareMonitorLib | 0.9.6 | [MPL-2.0](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/3d331e3370efb858411f19511373eff65a218701) |
| BlackSharp.Core | 1.0.7 | [MPL-2.0](https://github.com/Blacktempel/BlackSharp/tree/c70b735c6cec123ee8a046ac4a0bc6c606f52cf0) |
| DiskInfoToolkit | 1.1.2 | [MPL-2.0](https://github.com/Blacktempel/DiskInfoToolkit/tree/25319eae5781e75bcf141e844ceab2afe94d40ea) |
| RAMSPDToolkit-NDD | 1.4.2 | [MPL-2.0](https://github.com/Blacktempel/RAMSPDToolkit/tree/3b47b960e0830fef344624ad5e389675d5f0a1ce) |
| HidSharp | 2.6.4 | Apache-2.0 |
| Microsoft.Data.Sqlite / Core | 11.0.1 | [MIT](https://github.com/dotnet/dotnet/tree/d203efbcc95e6e682202de9bfe890a1bfd20a3f9) |
| SQLite | 3.53.4 | [Public domain](https://sqlite.org/copyright.html) |
| SQLitePCLRaw bundle/config/core/provider | 3.0.5 | [Apache-2.0](https://github.com/ericsink/SQLitePCL.raw/tree/ed046114d5a30534e13294d94d78eb73de896ad4) |
| System.IO.Ports | 10.0.3 | MIT and third-party notices |
| System.CodeDom | 10.0.2 | MIT and third-party notices |
| System.Management | 10.0.2 | MIT and third-party notices |
| .NET, Windows Desktop and ASP.NET Core runtime packs | 10.0.16 | MIT and third-party notices |
| PawnIO.Modules (embedded in LibreHardwareMonitorLib) | 0.2.2 | [LGPL-2.1](https://github.com/namazso/PawnIO.Modules/tree/0.2.2) |

The original LibreHardwareMonitor notices include Aga.Controls and PawnIO.Modules. DiskInfoToolkit notices include CrystalDiskInfo. SQLitePCLRaw notices include SQLite and Microsoft Open Technologies acknowledgments. See the original notices for copyright and license terms.

PawnIO driver installation is optional and is not intentionally included in this distribution. Embedded PawnIO modules are distinct from the driver. Their LGPL obligations still apply.

The linked upstream revisions identify source locations; they do not replace any applicable corresponding-source or relinking obligations. Consult the release's accompanying source materials and original licenses.

Mono.Posix.NETStandard runtime assets are excluded from the Windows x64 distribution.
