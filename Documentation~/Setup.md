# Setting up Nucleus EOS

This guide goes from an empty Epic Developer Portal product to two players connected over EOS P2P. It sets things up in three steps: the Developer Portal, PlayEveryWare's EOS plugin, then the transport. If you bring the EOS SDK another way, do the portal step, then skip to [Without PlayEveryWare](#without-playeveryware).

## 1. The Epic Developer Portal

Sign in at [dev.epicgames.com/portal](https://dev.epicgames.com/portal) with an Epic account in your organisation.

1. Create a product. You can rename it later.
2. Add a client policy, then a client. In **Product Settings > Clients**, under **Client policies**, add a client policy of the predefined **Peer2Peer** type, Epic's policy for peer-hosted matches. It already has **User required** checked. Then under **Clients**, add a client that uses it.
3. Copy the SDK credentials. The **SDK Download & Credentials** tab of **Product Settings** lists the Product ID, the Sandbox ID, the Deployment ID, and the client's Client ID and Client Secret.
4. Only for Epic account logins, Dev Auth included: open the product's application under **Epic Account Services** and set up **Permissions** (Basic Profile is always on) and **Linked clients**, where you pick the client from step 2 and save. **Brand settings** can wait while you develop: until Epic's brand review passes, only accounts in your organisation can log in. Device ID and external token logins go through the Connect interface alone and do not need this.

The Developer Portal's layout changes from time to time. If a name here does not match, Epic's documentation at [dev.epicgames.com/docs](https://dev.epicgames.com/docs) is the authority.

## 2. PlayEveryWare's EOS plugin

The transport is built against PlayEveryWare's plugin 6.2.0.

1. Install it. In the Package Manager, **+ > Install package from git URL**, add `https://github.com/PlayEveryWare/eos_plugin_for_unity_upm.git#v6.2.0`. Git LFS must be installed.
2. Configure it. Open **EOS Plugin > EOS Configuration** and paste in the product name, the IDs and the client credentials from step 1. The plugin generates an encryption key for the client credentials, which the **Key** button next to them shows; EOS uses it only for Player Data Storage and Title Storage. The product version can be any number, but it cannot be empty. Click **Save All Changes**. The plugin writes the configuration to `Assets/StreamingAssets/EOS`.
3. Add EOSManager to the scene. Add the `EOSManager` component to a GameObject in each scene that uses EOS. The plugin's `Singletons.prefab` does the same, but in 6.2.0 it ships only with the plugin's Standard Samples, which must be imported from the Package Manager first. `EOSManager` creates the platform when it wakes and ticks it every frame on the main thread, which is what the transport expects.

PlayEveryWare's own [configuration guide](https://github.com/EOS-Contrib/eos_plugin_for_unity/blob/stable/com.playeveryware.eos/Documentation~/configure_plugin.md) has screenshots of each step.

## 3. The transport

1. Install Nucleus EOS. In the Package Manager, **+ > Install package from git URL**, add `https://github.com/maxkratt/nucleus-eos.git`. With PlayEveryWare installed it compiles on its own.
2. Add the transport component. Add an `EosNetworkTransport` beside the scene's `UnityTransportManager`. Its fields are the socket name, the relay mode, the host to join, the maximum connections, the connecting timeout, the EOS packet queue caps and the log level. While playing, a host's Product User ID appears at the top of its inspector with a Copy button, above live rows for the link, the players and the packet queues. The host and every player must use the same socket name and relay mode.
3. Log in and hand the transport a provider. Create the provider before logging in, then pick one login:

```csharp
using Epic.OnlineServices;
using Nucleus.Integrations.EOS;
using Nucleus.Integrations.EOS.PlayEveryWare;
using Nucleus.Integrations.Unity.Managers.Transports;

PlayEveryWarePlatformProvider provider = new();

// Pick one.
Result result = await provider.LoginWithDeviceIdAsync("Player");
// Result result = await provider.LoginWithDevAuthAsync("localhost:8888", "Player1");
// Result result = await provider.LoginWithEpicAccountAsync();

// EosNetworkTransport.EosTransport is null until the transport manager has added the transport.
await unityTransportManager.EnsureAddedAsync();

EosTransport transport = eosNetworkTransport.EosTransport;
transport.PlatformProvider = provider;
```

4. Host or join. The host starts with `unityTransportManager.StartHostAsync(eosNetworkTransport)`, and shares its Product User ID (`provider.LocalUserId.ToString()`) with its players. A player sets the host's ID, then starts its client:

```csharp
transport.HostUserId = ProductUserId.FromString(hostProductUserIdString);
await unityTransportManager.StartClientAsync(eosNetworkTransport);
```

For a fixed host, such as a test against your own machine, type its ID into **Host to Join** on the component instead. A `HostUserId` set in code wins over it.

How players learn the host's ID is up to the game: a join code, described next, a friend invite, or the Newfarm directory that host migration uses.

### Join codes

`EosJoinCodes`, in the `Nucleus.Integrations.EOS.Lobbies` assembly and namespace, shares the host's ID as a 6 character code that players can read out or type. The host's code names a public EOS lobby with only the host in it, and a player's lookup reads that lobby's owner without joining it.

```csharp
EosJoinCodes joinCodes = new(provider);

// Host, once its server runs.
Result openResult = await joinCodes.OpenAsync();
string code = joinCodes.Code;

// Player, before starting the client. Case, spaces and hyphens in the typed code do not matter.
EosHostLookup lookup = await joinCodes.FindHostAsync(typedCode);

if (lookup.Result is Result.Success)
    transport.HostUserId = lookup.HostUserId;
```

- The client policy must allow lobbies. The predefined Peer2Peer policy does. A custom policy needs the Lobbies actions `connect`, `readLobby` and `findLobbies`; without them EOS answers `ClientPolicyMissingAction`.
- The code does not follow the server. Open it once the server runs, close it with `CloseAsync` when the server stops, and dispose the object when done.
- `CodeLost` reports that EOS closed the lobby on its own. Connected players stay connected; open a new code to let more in.
- A code is not a password: anyone who has it or guesses it finds the host. Refuse players with `ConnectionRequestCheck` or an authenticator.
- After a host migration the old code is gone, so the new host opens its own.
- Epic advises against mixing lobbies that choose their own ID, as these do, with lobbies that do not. If your game already runs its own lobbies, put the host's ID in those instead.

### Host migration

Host migration keeps a session alive when its host leaves or crashes: a remaining player takes over, and the others reconnect to it by its Product User ID. It needs Nucleus Pro. With a Free `Nucleus.dll` the component still compiles, but every session call returns `false`.

1. Add an `EosHostMigration` beside the `EosNetworkTransport`, on the same GameObject. Having it there is what turns host migration on.
2. Choose the directory. Sessions are registered with a Newfarm directory, which tells the players who hosts next. **Directory Address** and **Directory Port** start at the public one, `newfarm.nucleus-networking.com` on port 47778. To use your own, set them before the transport is added.
3. Log every player in to the same EOS product before it hosts or joins, since any of them may become the host.
4. Host and join as in [The transport](#3-the-transport). A server opens its session once it is running, and each client is told which session it is in when it authenticates.

`SessionId` identifies the session. A player that has it can call `JoinSessionAsync(sessionId)` to join whoever hosts now, without the host's Product User ID, once the transport has been added. `TrySurrenderHostingSession` hands the session to another player without leaving it.

To react to a handover, derive from `EosHostMigration` and override `OnPromoting`, `OnPromoted`, `OnRejoined`, `OnAbandoned` or `OnSessionOpenFailed`.

### Which login to use

- Device ID needs no account and no user interaction, so it suits testing and games without accounts. The user is tied to the device and is lost if the device is wiped.
- Dev Auth is for development only. Run the Developer Authentication Tool from the `SDK/Tools` folder of the EOS SDK download (`EOS_DevAuthTool`), enter a port for it to listen on, sign in with an Epic account in your organisation and name the credential. Pass the tool's host and port and that name to `LoginWithDevAuthAsync`. Each credential is one Epic account, so two instances on one machine need two credentials, or one logs in with its Device ID instead.
- Epic account opens Epic's account portal the first time, then logs in without asking.
- An external token, such as a Steam session ticket, goes through `LoginWithExternalTokenAsync`.

`EOSManager` refreshes the login before it expires. Keep to one login type per run.

### Building for Android

PlayEveryWare's plugin 6.2.0 does not build for Android on Unity 6.6 by itself. This package corrects the plugin's Gradle files during the build, so there is nothing to set up. It does so only for plugin 6.2.0, and was run with Unity 6000.6.3f1 on an ARM64 phone.

- `Assets/Plugins/Android/gradleTemplate.properties`: the plugin creates it on the first Android build, and the package corrects its `unityStreamingAssets` entry.
- The plugin's `eos_dependencies.androidlib` module: its build file is replaced in the generated Gradle project, so edits to the copy in `Assets` have no effect. To add an Android dependency, use your own Gradle template.
- Core library desugaring, which the EOS SDK requires: turned on in the launcher, unless your own launcher template already does.

Use a Device ID, Epic account or external token login on a phone. Dev Auth's `localhost` would be the phone itself.

A phone that leaves the app for more than about 30 seconds is dropped by the host with `TimedOut`, and finds its link closed when it returns, so join again from there.

### Samples

Import these from the Samples tab of Nucleus EOS in the Package Manager. To run one in a build, add its scene to the build's scene list.

Quick Start and Host Migration spawn networked prefabs. After importing either, open **Tools > Nucleus** and run **Rebuild Network Prefab Collection** from the **Build** tab, before making a build. Their materials need the Universal Render Pipeline.

Two instances on one machine need two Product User IDs, so log one in with its Device ID and the other with [Dev Auth](#which-login-to-use).

#### Quick Start sample

Host to get a join code, or type one to join, then move a capsule with WASD. It logs in with the Device ID on its own. To run the Editor beside a build, make the build first, then enter a Dev Auth credential on the scene's `QuickStartSample` object.

`EosQuickStartSample` is the script to copy into a game. The scene's `NetworkPlayerSpawner` spawns the players.

#### Host Migration sample

Needs Nucleus Pro. Log in, host, and give the other players the session ID. Then press **Hand over hosting**, or close the host: another player takes over, the cubes carry on circling, and every player keeps its avatar. A player that comes back joins by the same session ID and gets its avatar back.

After the host closes or crashes, the others wait for the directory to notice before one of them takes over.

In your own game, turn off **Extrapolation Enabled** on the `NetworkTransform` of anything that must hold its place during that wait, as this sample's prefabs do. Left on, moving objects coast in a straight line until the new host takes them over.

#### Host and Join sample

The Host and Join sample logs in, hosts and joins from an IMGUI screen. Import it from the Samples tab of Nucleus EOS in the Package Manager, open its `HostAndJoin` scene and add that scene to the build's scene list. Run it in the Editor and in a standalone build on the same PC, one logged in with Dev Auth and the other with its Device ID, since two instances need two Product User IDs. Copy the host's ID into the joining instance, or open a join code on the host and type that, and press **Join**.

## Without PlayEveryWare

The transport only needs an `IEosPlatformProvider`: an object that hands over a platform and a logged-in Product User ID, and says when either appears or is about to go. The game still owns everything else:

- It creates the platform, logs in through the Connect interface, and keeps that login fresh.
- It ticks the platform on the thread that runs the Nucleus network loop, Unity's main thread.
- It raises `Releasing` before releasing the platform, so the transport closes its connections while EOS still exists. A call after the release crashes inside the native library.

Two things replace what PlayEveryWare brought. The package's assemblies compile only when `com.playeveryware.eos` is installed or `NUCLEUS_EOS` is defined, so add `NUCLEUS_EOS` to the scripting define symbols. They also reference the EOS C# SDK as an assembly named `com.Epic.OnlineServices`, so bring the SDK's C# source under an assembly definition of exactly that name.

A provider for a platform the game created itself:

```csharp
#nullable enable annotations
using Epic.OnlineServices;
using Epic.OnlineServices.Connect;
using Epic.OnlineServices.Platform;
using Nucleus.Integrations.EOS;

public sealed class GamePlatformProvider : IEosPlatformProvider
{
    public event ReadyHandler? Ready;
    public event ReleasingHandler? Releasing;

    public PlatformInterface? PlatformInterface { get; private set; }
    public ProductUserId? LocalUserId { get; private set; }
    public bool IsReady => PlatformInterface is not null && LocalUserId is not null;

    // Call once a Connect login has succeeded.
    public void SetLoggedIn(PlatformInterface platformInterface, in LoginCallbackInfo loginCallbackInfo)
    {
        PlatformInterface = platformInterface;
        LocalUserId = loginCallbackInfo.LocalUserId;

        Ready?.Invoke(this);
    }

    // Call just before releasing the platform.
    public void NotifyReleasing()
    {
        Releasing?.Invoke(this);

        PlatformInterface = null;
        LocalUserId = null;
    }
}
```

And the game side, which logs in, hands the provider to the transport, ticks the platform and shuts down in the right order:

```csharp
#nullable enable annotations
using Epic.OnlineServices;
using Epic.OnlineServices.Connect;
using Epic.OnlineServices.Platform;
using Nucleus.Integrations.EOS.Unity;
using UnityEngine;

public class GameEosLogin : MonoBehaviour
{
    [SerializeField]
    private EosNetworkTransport _eosNetworkTransport;
    private readonly GamePlatformProvider _gamePlatformProvider = new();
    private PlatformInterface _platformInterface;

    public void Login(PlatformInterface platformInterface, Credentials credentials)
    {
        _platformInterface = platformInterface;

        LoginOptions loginOptions = new() { Credentials = credentials };
        platformInterface.GetConnectInterface().Login(ref loginOptions, clientData: null, OnConnectLogin);
    }

    public void Shutdown()
    {
        _gamePlatformProvider.NotifyReleasing();
        _platformInterface.Release();
    }

    private void OnConnectLogin(ref LoginCallbackInfo loginCallbackInfo)
    {
        if (loginCallbackInfo.ResultCode is not Result.Success)
            return;

        _gamePlatformProvider.SetLoggedIn(_platformInterface, loginCallbackInfo);

        // The transport manager must have added the transport by now.
        _eosNetworkTransport.EosTransport!.PlatformProvider = _gamePlatformProvider;
    }

    private void Update() => _platformInterface?.Tick();
}
```

A real game also handles the logins that fail with `InvalidUser` by creating the user with `ConnectInterface.CreateUser`, and logs in again when `ConnectInterface.AddNotifyAuthExpiration` warns that the login is about to expire, raising `Ready` once more when it succeeds. `PlayEveryWarePlatformProvider` in this package shows the first; with PlayEveryWare, `EOSManager` does the second.
