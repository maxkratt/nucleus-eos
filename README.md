# Nucleus EOS

An Epic Online Services P2P transport for the Nucleus netcode engine. Players host and join each other by Product User ID, with NAT punch-through and Epic's relay as the fallback.

Early work: connections, sending and receiving are written but not yet run between two EOS users.

## Requirements

- Unity 6.5 (6000.5) or later.
- Nucleus 0.5.0 or later, in `Assets/Nucleus`.
- The EOS C# SDK (`Epic.OnlineServices`). The transport is built against PlayEveryWare's EOS plugin 6.2.0 (`com.playeveryware.eos`).

## Install

In the Package Manager, **+ > Install package from git URL**, add:

```
https://github.com/maxkratt/nucleus-eos.git
```

With PlayEveryWare's plugin installed the package compiles on its own. Without it, the package compiles to nothing; if you bring the EOS SDK another way, add `NUCLEUS_EOS` to the scripting define symbols.

## Setup

The transport never creates the EOS platform, never logs in and never ticks the platform. An `IEosPlatformProvider` hands it the platform and the logged-in Product User ID, and the platform is ticked on the thread that runs the Nucleus network loop (Unity's main thread).

With PlayEveryWare's plugin, use `PlayEveryWarePlatformProvider` (namespace `Nucleus.Integrations.EOS.PlayEveryWare`) with an `EOSManager` in the scene. Log in through `EOSManager` yourself, or with one of the provider's login methods:

```csharp
PlayEveryWarePlatformProvider provider = new();
Result result = await provider.LoginWithDeviceIdAsync("Player");
transport.PlatformProvider = provider;
```

`LoginWithEpicAccountAsync` and `LoginWithExternalTokenAsync` cover Epic accounts and other identity providers. `EOSManager` refreshes the Connect login before it expires. Without PlayEveryWare, implement `IEosPlatformProvider` yourself.

## Known limits

- No Unity component or inspector yet; the transport is set up from code.
- Starting a server disconnects this peer's client from any other host it is joined to, because both would drain the user's single EOS receive queue.
- No dedicated servers, since EOS P2P needs a logged-in user, and no WebGL, since EOS does not support it.
