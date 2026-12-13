# Nucleus EOS

An Epic Online Services P2P transport for the Nucleus netcode engine. Players host and join each other by Product User ID, with NAT punch-through and Epic's relay as the fallback.

Status: in testing. Two EOS users have connected on one PC, and an Android phone on mobile data has joined a Windows host on another network. iOS has not been run yet. See Tested below.

The core depends only on Epic's C# SDK, so PlayEveryWare's plugin is optional. `Documentation~/Setup.md` walks through the Epic Developer Portal, PlayEveryWare and the transport, and shows a provider for a game that brings its own EOS. `Documentation~/DesignNotes.md` explains the design and records the bugs that running it turned up.

## Requirements

- Unity 6.5 (6000.5) or later.
- Nucleus 0.6.0 or later, in `Assets/Nucleus`.
- The EOS C# SDK (`Epic.OnlineServices`). The transport is built against PlayEveryWare's EOS plugin 6.2.0 (`com.playeveryware.eos`).

## Install

In the Package Manager, **+ > Install package from git URL**, add:

```
https://github.com/maxkratt/nucleus-eos.git
```

With PlayEveryWare's plugin installed the package compiles on its own. Without it, the package compiles to nothing; if you bring the EOS SDK another way, add `NUCLEUS_EOS` to the scripting define symbols; `PlayEveryWarePlatformProvider` then stays out of the build, since it compiles only with the plugin.

## Setup

Add an `EosNetworkTransport` component beside the scene's `UnityTransportManager`. It sets the socket name, the relay mode, the maximum connections, the EOS packet queue caps and how long a client waits for the host to answer (30 seconds by default, since EOS can take several seconds after login to start signalling). The host and its players must use the same socket name and relay mode, since `NoRelays` and `ForceRelays` cannot connect to each other.

The transport never creates the EOS platform, never logs in and never ticks the platform. An `IEosPlatformProvider` hands it the platform and the logged-in Product User ID, and the platform is ticked on the thread that runs the Nucleus network loop (Unity's main thread).

With PlayEveryWare's plugin, use `PlayEveryWarePlatformProvider` (namespace `Nucleus.Integrations.EOS.PlayEveryWare`) with an `EOSManager` in the scene. Create the provider before logging in, then log in through `EOSManager` yourself or with one of the provider's login methods:

```csharp
using Epic.OnlineServices;
using Nucleus.Integrations.EOS;
using Nucleus.Integrations.EOS.PlayEveryWare;

PlayEveryWarePlatformProvider provider = new();
Result result = await provider.LoginWithDeviceIdAsync("Player");

// EosNetworkTransport.EosTransport is null until the transport manager has added the transport.
EosTransport transport = eosNetworkTransport.EosTransport;
transport.PlatformProvider = provider;

// On a joining player only: the host's Product User ID, shared by the game.
transport.HostUserId = ProductUserId.FromString(hostProductUserIdString);
```

`LoginWithEpicAccountAsync` and `LoginWithExternalTokenAsync` cover Epic accounts and other identity providers, and `LoginWithDevAuthAsync` logs in through EOS's Developer Authentication Tool during development. `EOSManager` refreshes the Connect login before it expires. Without PlayEveryWare, implement `IEosPlatformProvider` yourself; `Documentation~/Setup.md` has an example.

The Host and Join sample, in the package's Samples tab in the Package Manager, is a scene that does all of this with PlayEveryWare's plugin.

### Join codes

The game decides how players learn the host's Product User ID. `EosJoinCodes` (namespace `Nucleus.Integrations.EOS.Lobbies`) does it with a 6 character code, kept in an EOS lobby:

```csharp
EosJoinCodes joinCodes = new(provider);

// Host, once its server runs. Show joinCodes.Code to the players.
Result openResult = await joinCodes.OpenAsync();

// Player, before starting the client.
EosHostLookup lookup = await joinCodes.FindHostAsync(typedCode);

if (lookup.Result is Result.Success)
    transport.HostUserId = lookup.HostUserId;
```

Close the code with `CloseAsync` when the server stops, and dispose the object when done. `Documentation~/Setup.md` covers the client policy it needs and what it does not do.

## Tested

| What | Where | Result |
|---|---|---|
| Host in the Editor, join from a standalone build, allow relays | Windows, one PC, Nov 18, 2026 | Connected directly and authenticated; the host leaving reached the build as `ClosedByPeer` |
| Join from a phone on mobile data, relays allowed and forced, 4 MiB bursts to the host | Galaxy A15 to Windows on a home network, strict NATs on both, Dec 12, 2026 | Connected, through Epic's relay when forced; every payload intact and in order |
| The same with relays disabled or mismatched | As above | Timed out cleanly with `TimedOut`, and the next join worked |
| A phone moving from Wi-Fi to mobile data mid-session | As above | The link recovered in about 4 seconds and the session continued |
| Join by a join code, 4 MiB burst to the host | Windows, one PC, Dec 13, 2026 | Found the host, connected directly and authenticated; every payload intact |
| Leaving play mode with a session open | Windows Editor | Shuts down cleanly; was a native crash |

Not yet run: a phone as the host, host migration between more than two players or across networks, and iOS.

## Known limits

- Starting a server disconnects this peer's client from any other host it is joined to, because both would drain the user's single EOS receive queue.
- No dedicated servers, since EOS P2P needs a logged-in user, and no WebGL, since EOS does not support it.
- Consoles need Epic's console SDKs and are not supported.
