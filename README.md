![Nucleus EOS: NAT punch-through, Epic relay, Join codes](Documentation~/banner.svg)

An [Epic Online Services](https://onlineservices.epicgames.com) P2P transport for the [Nucleus](https://nucleus-networking.com) netcode engine. Players host and join each other by Product User ID, with NAT punch-through and Epic's relay as the fallback.

It depends only on Epic's C# SDK. PlayEveryWare's EOS plugin is supported but optional.

## Requirements

- Unity 6.5 (6000.5) or later.
- Nucleus 0.8.x, in `Assets/Nucleus`.
- The EOS C# SDK (`Epic.OnlineServices`). The transport is built against the one in PlayEveryWare's EOS plugin 6.2.0 (`com.playeveryware.eos`).

## Versioning

**EOS 0.8.0 targets Nucleus 0.8.x.** The Git tag `nucleus-0.8.0` pins this release. The first two numbers match the Nucleus major and minor version. The last number counts updates to this transport, so it can differ from your Nucleus patch version.

The `nucleusCompatibility` field in `package.json` gives the supported range, including the minimum and excluding the upper bound.

## Install

In the Package Manager, choose **+ > Install package from git URL** and enter:

```
https://github.com/maxkratt/nucleus-eos.git#nucleus-0.8.0
```

If you use the EOS SDK without PlayEveryWare's plugin, also add `NUCLEUS_EOS` to the scripting define symbols. Without the plugin or that symbol, the package compiles to nothing.

## Quick start

This assumes PlayEveryWare's plugin is configured and the scene has an `EOSManager`, and an `EosNetworkTransport` beside its `UnityTransportManager`. The [setup guide](https://github.com/maxkratt/nucleus-eos/blob/master/Documentation~/Setup.md) covers getting there, the other logins, and using EOS without PlayEveryWare's plugin.

```csharp
using Epic.OnlineServices;
using Nucleus.Integrations.EOS;
using Nucleus.Integrations.EOS.PlayEveryWare;

// Create the provider before logging in.
PlayEveryWarePlatformProvider provider = new();
Result result = await provider.LoginWithDeviceIdAsync("Player");

// EosTransport is null until the transport manager has added the transport.
await unityTransportManager.EnsureAddedAsync();

EosTransport transport = eosNetworkTransport.EosTransport;
transport.PlatformProvider = provider;

// Host. Players need provider.LocalUserId.ToString() to join.
await unityTransportManager.StartHostAsync(eosNetworkTransport);

// Or join a host.
transport.HostUserId = ProductUserId.FromString(hostProductUserIdString);
await unityTransportManager.StartClientAsync(eosNetworkTransport);
```

Players can also join with a 6 character code instead of a Product User ID; see [join codes](https://github.com/maxkratt/nucleus-eos/blob/master/Documentation~/Setup.md#join-codes).

## Samples

Import them from the package's **Samples** tab in the Package Manager. Import **Shared** first: every other sample needs it. They all need PlayEveryWare's plugin, and each has a README with its setup and a test to run.

| Sample | What it shows |
|---|---|
| [Shared](https://github.com/maxkratt/nucleus-eos/blob/master/Samples~/Shared/README.md) | The panel skin, login and input code the other samples use. |
| [Quick Start](https://github.com/maxkratt/nucleus-eos/blob/master/Samples~/QuickStart/README.md) | Host or join with a 6 character code and move a capsule. Start here. |
| [Host and Join](https://github.com/maxkratt/nucleus-eos/blob/master/Samples~/HostAndJoin/README.md) | Log in with a Device ID or Dev Auth, host, join by Product User ID and send test payloads. |
| [Host Migration](https://github.com/maxkratt/nucleus-eos/blob/master/Samples~/HostMigration/README.md) | The session carries on under another player when its host hands it over, leaves or crashes. Needs Nucleus Pro. |
