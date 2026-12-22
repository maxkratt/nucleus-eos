# Changelog

## Nucleus EOS 0.8.0

- Aligned the package version with Nucleus 0.8.x and recorded the supported range in package.json.
- Added the nucleus-0.8.0 Git tag for installation through Package Manager. The transport code is unchanged from 0.4.1.

## Nucleus EOS 0.4.1
- Requires Nucleus 0.8.0, and follows its renames: the transport overrides `OnLocalClientLinkStateChanged` and reads `NetworkRole`, `Connection.SocketId` and `DelayedUInt32Pool`.
- `EosSessionHost.IsHostingLinkUp` and `IsJoinedLinkUp` are now `IsHosting` and `IsJoined`. The old names still work, marked obsolete.
- Host and Join sample: the outgoing queue limit field is now `_outgoingQueueMaximumKilobytes`; scenes keep their value.
- Samples: `SampleGUI.BeginPanel` and `EndPanel` are now `StartPanel` and `StopPanel`.

## Nucleus EOS 0.4.0

Hosts and clients must both run this version, because the socket names and the reliable packet format changed.

- Requires Nucleus 0.6.0 or later.
- Join codes: EosJoinCodes, in the new Nucleus.Integrations.EOS.Lobbies assembly, shares a host's Product User ID as a 6 character code through EOS Lobbies. The EOS client's policy must allow lobbies.
- Host migration (Nucleus Pro): an EosHostMigration component beside the EosNetworkTransport keeps a session alive when its host leaves or crashes. EosSessionHost is ported from the Steamworks transport.
- Three samples ship with the package, under Samples in the Package Manager: Quick Start, Host and Join, and Host Migration (Nucleus Pro). They need PlayEveryWare's plugin and the Shared sample imported beside them, and each has a README.
- EosNetworkTransport has new fields: Host to Join (the host's Product User ID as text; a host set in code wins), Connecting Timeout (30 seconds by default), incoming and outgoing packet queue limits, and Log Level.
- EosNetworkTransport's inspector shows the host's Product User ID with a Copy button, the link paths and the packet queues while playing, and flags a socket name EOS would refuse.
- Android builds work with PlayEveryWare's plugin 6.2.0 on Unity 6.6. The package corrects the plugin's Gradle files during the build, for that plugin version only.
- Documentation~/Setup.md: a setup guide, with an example provider for a game that logs in to EOS itself.
- Fixed: a player that left and joined again within 30 seconds reached Connected but never authenticated. Each client session now connects on its own socket name, EosTransportSettings.SocketName plus a random suffix, and asks again on a fresh name if the host refuses or does not answer, at most twice per connect.
- Socket names must be ASCII letters and digits, at most 24 of them. EosTransportSettings.IsValidSocketName checks one.
- Packets are matched to a peer by sender, not by socket name, so other EOS P2P traffic between the same users must avoid channels 0 and 1.
- A split reliable payload carries its length in the first piece, so the receiver rents its array once. A payload whose pieces do not add up to that length is dropped.
- EosTransport.TryGetPacketQueueInfo and QueryNatType no longer allocate.
- Repeated send refusals, receive failures and malformed packets are logged once and counted, not logged per packet.

## Nucleus EOS 0.3.0

- EosTransport.TryGetNetworkConnectionType reports whether a Connection's EOS link is direct or relayed. A link that moves between the two is logged.
- EosTransport.NatType holds the local NAT type, queried once a socket opens. QueryNatType asks again, and NatTypeQueried reports the result.
- EosTransport.TryGetPacketQueueInfo returns EOS's incoming and outgoing packet queue fill levels.
- The Host and Join sample shows the NAT type, the queue levels and each link's path while connected.

## Nucleus EOS 0.2.0

Run between two EOS users for the first time, on one PC. The shutdown, login and connection state fixes below came out of that run.

- EosNetworkTransport, a Unity component that adds the transport to a scene's UnityTransportManager with its socket name, relay mode and maximum connections.
- IEosPlatformProvider gains a Releasing event, raised just before the platform is released. EosTransport shuts itself down on it, so leaving play mode no longer crashes the Editor in EOS_P2P_ClearPacketQueue. Custom providers must now implement the event.
- PlayEveryWarePlatformProvider records the user from the Connect logins it hears rather than reading EOSManager's, which with domain reload off kept a user from the previous play session. Create the provider before logging in.
- PlayEveryWarePlatformProvider.LoginWithDevAuthAsync logs in through EOS's Developer Authentication Tool.
- Fixed: a client stepped through Disconnecting and Disconnected on its way from Connecting to Connected.
- Closing a socket no longer stops part way when the EOS C# wrapper throws while removing a notification, which happens with domain reload off.

## Nucleus EOS 0.1.0

First version. Connections, sending and receiving are written but have not been run between two EOS users yet.

- EosTransport, a server and client socket pair over EOS P2P. Clients join a host by its Product User ID.
- IEosPlatformProvider hands the transport the EOS platform and the logged-in user. The transport never logs in or ticks the platform itself.
- EosTransportSettings: socket name, relay mode and queue sizes. Max connections and timeouts come from the Nucleus configuration.
- Reliable maps to ReliableOrdered on channel 0, Unreliable to UnreliableUnordered on channel 1.
- Reliable payloads larger than 1170 bytes are split and rejoined. Payloads over 16 MiB are dropped.
- The server refuses requests once full, or when ConnectionRequestCheck declines them.
- PeerConnectionClosed reports EOS's close reason.
- A kicked client still receives the kick reason before its connection closes.
- A host's own client pairs with its server in process and never crosses EOS. HostUserId is ignored while this peer's server runs.
- The package compiles only when NUCLEUS_EOS is defined. PlayEveryWare's plugin defines it.
- PlayEveryWarePlatformProvider reads the platform and user from PlayEveryWare's EOSManager, with optional Device ID, Epic account and external token logins and a login timeout. EOSManager refreshes the Connect login.

Known limits:

- No Unity component yet; the transport is set up from code.
- Starting a server disconnects this peer's client from any other host it is joined to.
