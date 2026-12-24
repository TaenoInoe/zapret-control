# Third-Party Notices

Zapret Control Panel is an independent wrapper. The MIT licence in [LICENSE](LICENSE)
applies only to Taeno's original wrapper code, documentation, tests and build
scripts. It does not replace or relicense any third-party component.

The full licence texts referenced below are supplied in [LICENSES](LICENSES/).
Keep this file and that directory with every public source archive, binary
release and installed copy. Names and trademarks are used only to identify the
original projects; no endorsement or affiliation is implied.

## Summary

| Component | Copyright / author | Licence | Supplied text |
|---|---|---|---|
| Zapret Classic and Zapret 2 engines, strategies and scripts, packaged by Flowseal | Copyright (c) 2016–2026 bol-van; Copyright (c) 2024–2026 Flowseal | MIT (as stated in the Flowseal bundle) | [Flowseal-zapret-MIT.txt](LICENSES/Flowseal-zapret-MIT.txt) |
| Original zapret project by bol-van | Copyright (c) 2016–2024 bol-van | MIT | [bol-van-zapret-MIT.txt](LICENSES/bol-van-zapret-MIT.txt) |
| WinDivert | Copyright © Basil 2011–2022; author basil00 and contributors | Dual LGPLv3 / GPLv2; this distribution relies on the LGPLv3 option | [WinDivert-LICENSE.txt](LICENSES/WinDivert-LICENSE.txt) |
| Cygwin runtime (`cygwin1.dll`, version 3.4.10) | Copyright © Cygwin Authors 1996–2023 | LGPLv3 or later for the Cygwin DLL, as stated by the project | [Cygwin-CYGWIN_LICENSE.txt](LICENSES/Cygwin-CYGWIN_LICENSE.txt), [Cygwin-COPYING.LIB.txt](LICENSES/Cygwin-COPYING.LIB.txt) |
| tg-ws-proxy 1.12.0 | Copyright (c) 2026 Flowseal | MIT | [tg-ws-proxy-MIT.txt](LICENSES/tg-ws-proxy-MIT.txt) |
| QRCoder 1.6.0 | Copyright (c) 2013–2018 Raffael Herrmann | MIT | [QRCoder-MIT.txt](LICENSES/QRCoder-MIT.txt) |
| Microsoft .NET and Windows Desktop runtime | Microsoft Corporation and contributors | Microsoft .NET licence and third-party notices | [Microsoft-.NET-LICENSE.txt](LICENSES/Microsoft-.NET-LICENSE.txt), [Microsoft-.NET-ThirdPartyNotices.txt](LICENSES/Microsoft-.NET-ThirdPartyNotices.txt) |

## Zapret engines and Flowseal bundle

The installer embeds two official upstream archives without modification by
Zapret Control Panel:

- `classic-1.9.9d.zip` — `winws.exe`, profile scripts, binary payloads, lists and utilities;
- `modern-2.0.0.zip` — `winws2.exe`, Lua profiles, binary payloads, lists and utilities.

MIT requires that the copyright notice and permission notice accompany copies
or substantial portions of the software. The classic archive already carries
`LICENSE.txt`. The modern archive does not; this notices package supplies the
MIT text for both. The original bol-van licence is also included so recipients
can see the upstream grant.

Sources:

- <https://github.com/Flowseal/zapret-discord-youtube>
- <https://github.com/bol-van/zapret>

## WinDivert (LGPLv3 option)

Zapret Control Panel redistributes `WinDivert.dll` and `WinDivert64.sys` as part of
the official Flowseal archives. The bundled driver reports WinDivert 2.2 and
Copyright © Basil 2011–2022. WinDivert is dual-licensed under LGPLv3 or GPLv2;
this project relies on the **LGPLv3** option and includes the upstream licence
text containing LGPLv3, GPLv3 and GPLv2.

WinDivert is a separate library, not part of Taeno's MIT-licensed wrapper.
Recipients retain the rights granted by LGPLv3, including rights to study,
modify and replace the library. Do not impose technical or legal restrictions
on those rights.

Upstream project and corresponding source:

- <https://github.com/basil00/WinDivert>
- WinDivert 2.2.2 release and source tag: <https://github.com/basil00/WinDivert/releases/tag/v2.2.2>
- Additional upstream notice: <https://basil00.github.io/WinDivert/>

For an unmodified upstream binary, the exact version can be obtained from the
upstream release/source tag. If a redistributed copy differs from the official
binary, the distributor must provide or offer the corresponding source for that
copy.

## Cygwin runtime

Both Flowseal archives include `cygwin1.dll`, file version 3.4.10:
`Copyright © Cygwin Authors 1996–2023`, company metadata Red Hat. The upstream
Cygwin notice states that the Cygwin DLL is licensed under the GNU Lesser
General Public License, version 3 or any later version. The notice and the
LGPLv3 text used by that release are included in `LICENSES`.

Cygwin is a separate library used by the upstream engine executables. It is not
part of Taeno's MIT-licensed wrapper.

Source for the noted version:

- <https://github.com/cygwin/cygwin/tree/cygwin-3.4.10>
- Project information: <https://cygwin.com/licensing.html>

## tg-ws-proxy

`TgWsProxy_windows.exe` version 1.12.0 is the unmodified official Flowseal
Telegram MTProto → WebSocket proxy, Copyright (c) 2026 Flowseal, MIT. Its licence
is embedded in the application resources and extracted next to the component.
The same text is included here as `tg-ws-proxy-MIT.txt`.

- <https://github.com/Flowseal/tg-ws-proxy>

## QRCoder

QRCoder 1.6.0, Copyright (c) 2013–2018 Raffael Herrmann, is used under the MIT
licence to generate offline Telegram proxy QR codes. The library is compiled
into the application; its copyright and permission notice are supplied here as
`QRCoder-MIT.txt`.

- <https://github.com/codebude/QRCoder>
- <https://www.nuget.org/packages/QRCoder/1.6.0>

## Microsoft .NET

The self-contained Windows x64 build redistributes Microsoft .NET and Windows
Desktop runtime files. The licence terms and third-party notices shipped with
the installed .NET distribution are included in `LICENSES`. They are provided
for redistribution compliance and do not imply endorsement by Microsoft.

- <https://github.com/dotnet/runtime>
- <https://dotnet.microsoft.com/legal>

## Notes

This file is an attribution and redistribution notice, not a legal opinion or
a guarantee that every distribution model is compliant. LGPL obligations can
depend on how a library is linked and distributed. The project owner should
review the final packaging before any public binary release.
