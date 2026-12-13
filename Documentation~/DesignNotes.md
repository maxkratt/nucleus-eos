# Design notes

Why the transport is built the way it is, and what running it turned up. Each entry found by running the package names what was seen, the cause and what the code does about it.

## Choices

### The core depends only on Epic's C# SDK

`Nucleus.Integrations.EOS` references `Epic.OnlineServices` and nothing else. It never creates the platform, never logs in and never ticks it; an `IEosPlatformProvider` hands it the platform and the logged-in Product User ID. PlayEveryWare's plugin is the common way to get the SDK into Unity, so `PlayEveryWarePlatformProvider` is shipped, in its own assembly that compiles only when the plugin is installed. A game that brings the SDK another way implements the interface and defines `NUCLEUS_EOS` itself.

### Only reliable packets are split

The maximum transmission unit is read from `P2PInterface.MAX_PACKET_SIZE`, 1170 bytes, rather than hard-coded. Nucleus already keeps unreliable payloads inside the transport's maximum transmission unit, so only reliable payloads can be larger. Those are framed with a one-byte header (whole, first piece, piece, last piece) and sent in pieces of up to 1169 bytes on `ReliableOrdered`, which keeps the pieces in order, so no sequence numbers are needed. The first piece's header is followed by the payload's whole length in 4 bytes, so the receiver rents its array once at that size rather than growing it as pieces arrive; a stream whose pieces do not add up to that length is dropped. A payload that declares more than 16 MiB is dropped and the receiver skips to its last piece.

### Notifications are queued and applied on the network loop

EOS raises its P2P notifications inside the platform's Tick. They are queued there and applied in `ReceivePackets`, on the thread that runs the Nucleus network loop, so the provider must tick the platform on that same thread and no locking is needed. Connection events are applied before packets and closures after them, so a departing peer's last messages, a kick reason among them, reach the game first.

### A kick holds the EOS connection open briefly

EOS reports no delivery for a packet, so after a kick the server reports the peer gone at once but keeps its EOS connection open until the peer closes it or 3 seconds pass. Without the hold, closing the connection straight away could drop the kick reason in flight.

### The host's own client never crosses EOS

While a peer's server runs, its own client pairs with it in process and passes packets through in-memory queues. EOS also has a single receive queue per user, so a peer cannot be both a client of another host and a host itself: starting the server stops the client.

### The relay mode must match

`RelayControl.NoRelays` and `RelayControl.ForceRelays` cannot connect to each other, so the host and its players have to use the same value. Sharing it is left to the game, alongside the host's Product User ID.

### A join code is a lobby nobody joins

`EosJoinCodes` creates a lobby whose ID is the code, and a lookup searches for that ID and reads the owner. Letting the code be the lobby's ID means EOS refuses a code already in use, so there is no collision to detect, and creating the lobby is the only request a host makes. Players do not join it, since Nucleus already tracks who is in the session and a second member list could only disagree with it. The lobby still gets every slot EOS allows, because a full lobby is not found.

## Found by running it

### The Editor crashed in `EOS_P2P_ClearPacketQueue` on leaving play mode

PlayEveryWare's `EOSManager` releases the EOS platform when the application quits, which in the Editor is leaving play mode. That happens before the CoreManager shuts its transports down, so the transport's shutdown called into a released platform and crashed inside the native library. `IEosPlatformProvider.Releasing` is now raised just before the release, and `EosTransport` shuts itself down on it while the platform still exists. An EditMode test raises `Releasing` on a fake provider and checks that a connecting client stops; the crash itself is confirmed only by running in the Editor.

### A dead login carried into the next play session

`EOSManager` keeps the logged-in Product User ID in a static it never clears. With domain reload off, the next play session read that user, whose native handle died with the released platform, and the provider reported a login that never ran. `PlayEveryWarePlatformProvider` no longer reads `EOSManager`'s user: it records the user from the Connect logins it hears and forgets it when the platform is released, which is why it has to be created before logging in.

### `RemoveNotify*` threw after EOS had removed the notification

The EOS C# wrapper removes the native notification, then looks its own callback up by notification id in a static table, expecting exactly one. With domain reload off that table outlives the platform while EOS restarts its ids, so an id can match a callback left from an earlier play session and the lookup throws. The notification is gone either way, and the stale entry is never called, since EOS dispatches by client data rather than by id. `EosP2PSocket.Close` catches each removal on its own and logs a warning, so a close always finishes instead of leaving the socket open on a dead link.

### The client walked back through Disconnected before connecting

When EOS reported the link established, the client went Connecting, Disconnecting, Disconnected, Connecting, Connected. The state helper it used assumes a start from Disconnected and walks every step from there. The client now changes straight from Connecting to Connected. Seen in the first two-user run (Nov 18, 2026), where everything else, including the host leaving reaching the client as `ClosedByPeer`, ran without errors.
