# Changelog

## Nucleus EOS 0.4.0

- The package now requires Nucleus 0.6.0 or later, since the host migration component is always compiled.
- Join codes: EosJoinCodes, in the new Nucleus.Integrations.EOS.Lobbies assembly, shares a host's Product User ID through EOS Lobbies as a 6 character code. The host opens a code with OpenAsync and closes it with CloseAsync, players find the host with FindHostAsync, and CodeLost reports a code EOS closed on its own. The EOS client's policy must allow lobbies.
- The Host and Join sample opens a join code while hosting, and joins by code as well as by Product User ID, its `-eosJoin` launch argument included.
- The inspector's host ID shows in full in a tooltip, since a narrow inspector clips it.
- The Host and Join sample ships with the package: import it from the package's Samples tab in the Package Manager. It needs PlayEveryWare's plugin.
- EosNetworkTransport gains a Log Level field, carried to the new EosTransportSettings.LogLevel: the most detailed messages the transport logs, from Information (everything) to Disabled. The game-wide CodeBoost level still applies on top. The PlayEveryWare platform provider's login messages are not filtered by it.
- EosNetworkTransport's inspector shows the host's Product User ID with a Copy button while it hosts, live rows for the link path, the players' paths and the packet queues, and the fields under Connection, Session and a collapsed Advanced section. A socket name EOS would refuse is flagged.
- EosNetworkTransport gains a Host to Join field: the host's Product User ID as text, carried to the new EosTransportSettings.HostUserIdText. A client parses it when it connects while EosTransport.HostUserId is unset, so a host set in code still wins. The inspector warns when the text is not 32 hexadecimal digits.
- EosNetworkTransport gains incoming and outgoing packet queue limits, entered in KiB and carried to EosTransportSettings; 0 keeps a queue unlimited.
- EosTransportSettings.IsValidSocketName checks a socket name. Opening a socket now also refuses a name with characters other than ASCII letters and digits, which EOS rejects.
- Android builds work with PlayEveryWare's plugin 6.2.0 on Unity 6.6. The plugin's Gradle files are rejected by that Unity version, so the package corrects them during the build: the streaming assets entry of gradleTemplate.properties, the plugin module's build file, and core library desugaring in the launcher. It applies to plugin 6.2.0 only.
- Documentation~/Setup.md, a setup guide: the Epic Developer Portal, PlayEveryWare's plugin, then the transport, and an IEosPlatformProvider for a game that creates and logs in its own EOS platform.
- Host migration (Nucleus Pro, Nucleus 0.6.0 or later): an EosHostMigration component beside the EosNetworkTransport keeps a session alive when its host leaves or crashes. A remaining player takes over and publishes its Product User ID through a Newfarm directory, and the others rejoin it. EosSessionHost carries the session for NewfarmHostMigration, ported from the Steamworks transport's.
- EosNetworkTransport gains a Connecting Timeout field, 30 seconds by default, carried to Configuration.ConnectingTimeoutSeconds. A build's join timed out at 10 seconds because EOS's messaging connection took 6 seconds to come up after login.
- The Host and Join sample's `-eosSendBurst` launch argument sends a burst of test payloads to the host once the launch join authenticates. A run sent 64 payloads of 64 KiB from client to host, all intact and in order.
- Fixed: a player that left and joined again within 30 seconds was stuck at Connected for good and never authenticated. EOS reports a departure as an interruption, and swapped the returning player's new session into the old link without telling the host. Each client session now connects on its own socket name, EosTransportSettings.SocketName followed by EosTransportSettings.SessionSuffixLength random characters, and the host listens on every socket name and accepts the sessions of its own. A host still holding a returning player's lost session closes it and refuses the new request, and the client asks again on a fresh socket, when the host refuses it or has not answered in 12 seconds, at most twice per connect; a rejoin right after a crash connected in about 15 seconds. Hosts and clients must both run this version.
- A reliable payload split into pieces now carries its length in the first piece's header, so the receiver rents its reassembly array once at that size instead of growing it by doubling and copying as the pieces arrive. A stream whose pieces do not add up to the declared length is dropped. Hosts and clients must both run this version.
- EosTransportSettings.MaximumSocketNameLength is now 24, leaving room for the session suffix. Socket names must be alphanumeric.
- Packets are attributed to a peer by sender, not by socket name, so other EOS P2P traffic between the same users must use other channel numbers than the transport's 0 and 1.
- The Host and Join sample's `-eosHost` launch argument hosts once the Device ID login succeeds.
- EosTransport.TryGetPacketQueueInfo and QueryNatType no longer allocate: the transport takes the P2P interface once when the platform provider becomes ready, since the EOS C# wrapper creates a new one on every GetP2PInterface call.
- Warnings a peer or a failing EOS could repeat per packet log once: a send refusal once per peer until EOS accepts a packet for it again, a receive failure once until a packet arrives, and a malformed reliable packet once per peer until its connection closes. A recovery, or a refused peer's closure, reports how many refusals or failures were counted.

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
