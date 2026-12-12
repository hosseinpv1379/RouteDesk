# Xray TUN assessment for RouteDesk

Status (2026-12-12): **Xray connections are enabled as an opt-in.** Issue #7533 below is still open upstream. RouteDesk now bundles the pinned Xray-core 26.11.9 and Wintun in the x64 offline installer, runs Xray in an elevated host process, shows the UDP/DNS risk and requires the user's consent before the first Xray connection, and sets `policy.levels.0.connIdle` to 60 seconds to narrow (not close) the flow-reuse window. The Windows network validation listed at the end of this document has still not been performed.

Original status: do not enable Xray connections or publish an Xray-enabled build yet.

## Source review and pinned candidate

The upstream shallow clone requested for `tmp/v2rayN` could not run because this environment could not resolve `github.com`. The public source was inspected through the repository pages instead: [CoreManager.cs](https://github.com/2dust/v2rayN/blob/master/v2rayN/ServiceLib/Manager/CoreManager.cs) and [V2rayInboundService.cs](https://github.com/2dust/v2rayN/blob/master/v2rayN/ServiceLib/Services/CoreConfig/V2ray/V2rayInboundService.cs). They informed process lifetime and config-generation boundaries, but v2rayN's standard local inbounds do not establish that its behavior is suitable for RouteDesk's Windows process-selective TUN requirements.

The candidate official payload is Xray-core **v26.11.9**, Windows x64:

- URL: `https://github.com/XTLS/Xray-core/releases/download/v26.11.9/Xray-windows-64.zip`
- Expected SHA-256: `1262522266337b824f07beb8e1375786b437683b3890105469088f8e17e0a69d`
- Wintun bundled by the Xray Windows release workflow: **0.14.1**, sourced from `https://www.wintun.net/builds/wintun-0.14.1.zip`, expected SHA-256 `07c256185d6ee3652e09fa55c0b673e2624b565e02c4b9091c79ca7d2f24ef51`.

Xray's official docs confirm Windows TUN through a side-by-side `wintun.dll`, `autoSystemRoutingTable`, WFP DNS/misconfigured-family leak filters, and `autoOutboundsInterface`. Its routing docs confirm full process paths and trailing-slash folder matches. Xray process matching is **case-sensitive** and uses forward slashes in JSON, so the app normalizes path syntax and, on Windows, resolves existing paths to on-disk casing before storing them.

## Blocking issue

Xray issue [#7533](https://github.com/XTLS/Xray-core/issues/7533) reports a reproducible Windows 11 bug on the latest v26.11.9 release: UDP flows are keyed by source address and port, retain the first packet's outbound for as long as 300 seconds, and do not re-run process routing for later packets. When Windows reuses that source port, a packet from a different process can inherit the old direct route. The report measured DNS and STUN packets leaving with the real address despite `autoSystemWfpBlockLeak` being enabled. The issue remains open in the public tracker.

This violates RouteDesk's core guarantee for UDP and DNS. Shortening idle time or blocking multicast would reduce some triggers but would not repair routing for all reused UDP source ports. Therefore the config generator is present for review and unit coverage, but the Xray Connect path is deliberately disabled. No Xray adapter, route, or WFP filter is created by RouteDesk in this build.

## Fallback review

Sing-box **1.14.8** (Windows x64; official release dated 2026-12-06) supports Windows TUN, strict routing and full process-path rules. The two-engine fallback of sing-box TUN plus Xray SOCKS was not selected: sing-box issue [#4199](https://github.com/SagerNet/sing-box/issues/4199) documents UDP source-port reuse pinning later packets to an earlier DNS hijack session, and [#4602](https://github.com/SagerNet/sing-box/issues/4602) documents a Windows IPv6 UDP socket storm. These are not proof that the proposed Xray-SOCKS composition fails, but they prevent treating it as a tested substitute. It would also add a second runtime and cleanup path. Sing-box is GPL-3.0-or-later; distribution would require a separate source/license review. No sing-box binary or code was added.

## Routing behavior encoded for review

`Core/XrayConfigBuilder.cs` emits an explicit TUN, VLESS proxy, direct, DNS and block outbound, and ordered routing rules. DNS port 53 is sent to the Xray DNS outbound and its resolver leg uses `streamSettings.sockopt.dialerProxy` to chain through the proxy; this applies to DNS for excluded apps too. Loopback and private/link-local LAN destinations are direct. TCP and UDP app rules use full paths; folders end in `/`. An empty Include list errors; empty Exclude defaults to proxy. If process ownership is unavailable in Include mode, Xray's unmatched fallback is direct. Multicast has no special rule and follows process/default routing; in Include mode, an unmatched system-owned multicast flow therefore goes direct. This overlaps with the documented trigger for the UDP-flow bug and reinforces the runtime block. The generator is not treated as an Xray-validated configuration until the pinned binary's `run -test` accepts it on Windows.

## Licensing and packaging

Xray-core is MPL-2.0. Its Windows release workflow includes the unmodified official Wintun DLL and `LICENSE-Wintun`; the Wintun ZIP contains the more permissive prebuilt-binary license (the Wintun source is GPL-2.0). The exact Xray and Wintun versions and hashes are recorded above. The project does not yet download, install, cache, launch, or package either payload; adding those paths before the UDP regression is resolved would make an unsafe engine available.

The app gates new Xray imports and route edits to a Windows x64 process on a Windows x64 OS. Existing Xray profile data remains readable on other builds, but no Xray connection is enabled on any architecture in this change.

## Validation still required

This environment is macOS, has no `dotnet` command or Windows test host, and has no VLESS test server. No test below has been performed here:

- Xray `run -test` against the generated JSON using v26.11.9.
- TCP/UDP/DNS/QUIC process split tests with two executable paths, including reused UDP source ports.
- Connection-state, engine-error, repeated-click, cross-engine disconnect, and recovery tests after the Xray engine boundary and process manager are implemented.
- Route, DNS, adapter and process cleanup after normal disconnect, crash, app restart, sleep/wake and Wi-Fi/Ethernet changes.
- Wintun payload hash and architecture verification on Windows, plus x64 installer/portable packaging.
- Sing-box/Xray SOCKS fallback UDP and cleanup tests.

The repository's test runner and x64 product build must still be run on a host with .NET SDK 10.0.404; the Windows network acceptance suite requires a Windows x64 machine and controlled VLESS server.
