![Nucleus EOS: NAT punch-through, Epic relay, Join codes](Documentation~/banner.svg)

An [Epic Online Services](https://onlineservices.epicgames.com) P2P transport for the [Nucleus](https://nucleus-networking.com) netcode engine. Players host and join each other by Product User ID, with NAT punch-through and Epic's relay as the fallback.

It depends only on Epic's C# SDK. PlayEveryWare's EOS plugin is supported but optional.

## Requirements

- Unity 6.5 (6000.5) or later.
- Nucleus 0.6.0 or later, in `Assets/Nucleus`.
- The EOS C# SDK (`Epic.OnlineServices`). The transport is built against the one in PlayEveryWare's EOS plugin 6.2.0 (`com.playeveryware.eos`).

## Install

In the Package Manager, choose **+ > Install package from git URL** and enter:

```
https://github.com/maxkratt/nucleus-eos.git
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

For a working scene, import a sample from the package's Samples tab in the Package Manager: Quick Start to host, join and move, Host and Join to test connections, or Host Migration (Nucleus Pro). The [setup guide](https://github.com/maxkratt/nucleus-eos/blob/master/Documentation~/Setup.md#samples) covers each.
