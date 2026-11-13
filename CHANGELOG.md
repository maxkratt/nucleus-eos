# Changelog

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
- The package compiles only when NUCLEUS_EOS is defined. PlayEveryWare's plugin defines it.

Known limits:

- A host cannot join its own server as a client yet.
- No Unity component yet; the transport is set up from code.
- One user hosting and joining another host on the same socket name at once can lose packets.
