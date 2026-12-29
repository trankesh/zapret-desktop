# Corresponding sources and provenance

The release's `Zapret-Desktop-<version>-third-party-sources.zip` supplies the source
archives below alongside the GUI EXE/ZIP, without charge. `prepare-third-party-sources.ps1`
fetches the original archives and verifies pinned SHA-256 values before packaging.
No downloaded source or binary is executed by this script.

### Service catalog

The original `assets/routes/*.txt` files come from [NetZapret](https://github.com/RixyPow/netzapret/tree/65ebe2bca56b9aada6e0f0b88856e676dc319d29/config/lists).
The expanded `assets/routes/catalog.tsv` incorporates selected domain suffixes from
[NetZapret](https://github.com/RixyPow/netzapret/tree/6fc3421c2c5790decde53259371edef559279704/config/lists)
and [v2fly/domain-list-community](https://github.com/v2fly/domain-list-community/tree/51adeaf86cb21c3a32963d9f4a42e2e3d29f7f9c/data).
The GUI ships a curated snapshot with additional domains, duplicate removal and local search aliases.
Each category heading is followed by tab-separated names, aliases and domain lists.
A leading `*` marks a popular service and `@name` includes the bundled `name.txt` list.
The GUI reads the catalog offline and applies only the rules the user selects.

### Service icons

[The icon manifest](SERVICE-ICONS.tsv) lists the original collection, URL and SHA-256 before rasterization or resizing for each of the 220 services and three preview applications. The resources are read from `assets/routes/services.zip` (SHA-256 `5C341EB855EC5B40EAE74721EC95E34976434D4731BB169F3C4131C231906C04`). No external icon service is contacted at runtime.

- 122 PNGs from [Dashboard Icons](https://github.com/homarr-labs/dashboard-icons/tree/a3b1928ca23eb004d33577c7473474aeb0d58bef), Apache-2.0.
- 28 PNGs from [@lobehub/icons-static-png 2.13.0](https://www.npmjs.com/package/@lobehub/icons-static-png/v/2.13.0), MIT.
- 48 SVGs from [Simple Icons 16.42.0](https://github.com/simple-icons/simple-icons/tree/16.42.0), CC0.
- 24 site favicons and one reCAPTCHA graphic. See [component notices](../THIRD-PARTY-NOTICES.md#service-and-application-icons) for credits and brand ownership.

### Zapret 2 process filters

The original Flowseal ZIP remains unchanged. A second resource, `assets/bundle/winws2-1.0.9-x64.zip` (SHA-256 `2772D6F04B4B6EBEA648F18AEDDED0497353EA2B73E55802D716E6A2DBA3CC1F`), contains only the unmodified x64 executable from [bol-van's Zapret 2 v1.0.9 release](https://github.com/bol-van/zapret2/releases/tag/v1.0.9). See the [source](https://github.com/bol-van/zapret2/tree/v1.0.9) and [MIT license](zapret2-MIT.txt).

- Upstream ZIP SHA-256 is `E0C9BCC6044E285717BAB15A2D32F9CB2EA1C266F51BCEA03277D6509E47789F`.
- SHA-256 of `binaries/windows-x86_64/winws2.exe` is `9F03A077DDF22CC5704176BD5C2BCBF54246F83BF3F04D001301F91E2408ED2D`.
- The program checks the original engine hash before selecting this compatibility copy. It checks the copy before use and stores it as `bin/winws2-gui-1.0.9.exe`. The Flowseal executable is retained. The x64 WinDivert and Cygwin dependencies match the Flowseal bundle.

### Embedded VPN engines

The GUI extracts the unmodified upstream executables for Windows amd64. The source bundle includes the corresponding tagged GitHub source archives.

* [sing-box 1.14.9](https://github.com/SagerNet/sing-box/releases/tag/v1.14.9), GPL-3.0-or-later. SHA-256 of sing-box.exe is `3B05BED4DCBFCAF2CEA3DE786486D8BCC0354582B104A31DB67C3A7C27FF9B2C`. [Source](https://codeload.github.com/SagerNet/sing-box/tar.gz/refs/tags/v1.14.9).
* [Xray-core 26.11.9](https://github.com/XTLS/Xray-core/releases/tag/v26.11.9), MPL-2.0. SHA-256 of xray.exe is `1CA7A2CF61BA2C5D20B21A80D405B57933939751081CB289F07BD8DDF7CC3185`. [Source](https://codeload.github.com/XTLS/Xray-core/tar.gz/refs/tags/v26.11.9).
* [ZXing.Net 0.16.11](https://www.nuget.org/packages/ZXing.Net/0.16.11) net48 assembly, Apache-2.0. SHA-256 of the signed NuGet archive is `7D39234D668E558B3D374D18116ED57021D7C0DF482801F1E1DB4F1DB9314EC3`. The unmodified `lib/net48/zxing.dll` is embedded in the EXE for offline QR decoding.
* [YamlDotNet 16.3.0](https://www.nuget.org/packages/YamlDotNet/16.3.0) net47 assembly, MIT. [Country flags](https://flagpedia.net/download/icons) are from the public-domain 80px PNG collection.

| Component | Source archive | SHA-256 |
| --- | --- | --- |
| WinDivert 2.2.2 | https://api.github.com/repos/basil00/WinDivert/tarball/v2.2.2 (commit `1789526ecfb9ff5397c94f9f54c1a3dc2fb60440`) | `b26a67dd9f58a899db1aa5b47a467c0efb98cf0d6cf357ec46c1198c260ccd7f` |
| Cygwin 3.4.10-1 | https://ftp.cvut.cz/mirrors/cygwin.com/x86_64/release/cygwin/cygwin-3.4.10-1-src.tar.xz | `ac70af0d4e644732f74946f55f7bafe010bab9b9da39a9327c3f0367f1fa43a2` |

The Cygwin source package includes its `cygwin.cygport` recipe and the complete
`newlib-cygwin-3.4.10.tar.bz2` source tarball, including their component notices.
WinDivert's archive includes driver/DLL sources, project files, build instructions
and its upstream LICENSE. See those archives for their respective build processes.
The GUI launches winws separately and does not link to the native DLLs itself.
You may use a separately built, compatible external Flowseal bundle in the GUI;
there is no requirement to use the embedded native binaries.

## Matching the distributed binaries

Compared without executing the files during release preparation:

- Flowseal's `cygwin1.dll` exactly matches `usr/bin/cygwin1.dll` from the publisher's
  `cygwin-3.4.10-1.tar.xz` package hosted on the same Cygwin mirror.
- Flowseal's x64 `WinDivert64.sys` matches the official
  [WinDivert-2.2.2-A.zip](https://github.com/basil00/WinDivert/releases/download/v2.2.2/WinDivert-2.2.2-A.zip).
  Compared with the official x64 DLL, Flowseal 2.0.0's `WinDivert.dll` differs
  at PE header offsets `0xd8` and `0xde`. The latter enables Dynamic Base.
  The [Zapret 2 build workflow](https://github.com/bol-van/zapret2/blob/a1adf7b868e65c8a77aab608c8bbd9ec8b30a256/.github/workflows/build.yml#L485)
  documents the packaging command `peflags --dynamicbase=true output/WinDivert.dll`.
- The embedded Flowseal 2.0.0 archive is unmodified and hash-pinned. Binary hashes
  are recorded in [the bundle notice](../assets/bundle/NOTICE.md).

This is a comparison to the publishers' binary packages and identification of
corresponding upstream sources, not a claim of a bit-for-bit reproducible local
build of the native components. The original WinDivert driver signature remains intact.

Original projects: [WinDivert / basil00](https://github.com/basil00/WinDivert),
[Cygwin](https://cygwin.com/licensing.html),
[zapret / bol-van](https://github.com/bol-van/zapret),
[Windows bundle / bol-van](https://github.com/bol-van/zapret-win-bundle),
[Flowseal](https://github.com/Flowseal/zapret-discord-youtube).
