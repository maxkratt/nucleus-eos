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

The transport never creates the EOS platform, never logs in and never ticks the platform. Implement `IEosPlatformProvider` to hand it the platform and the logged-in Product User ID, and tick the platform on the thread that runs the Nucleus network loop (Unity's main thread).

## Known limits

- A host cannot yet join its own server as a client.
- No Unity component or inspector yet; the transport is set up from code.
- One local user hosting and joining another host on the same socket name at once can lose packets, because both sockets drain that user's single EOS receive queue.
- No dedicated servers, since EOS P2P needs a logged-in user, and no WebGL, since EOS does not support it.
