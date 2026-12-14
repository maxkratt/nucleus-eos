# Host and Join

A panel for testing connections: log in with Dev Auth or a Device ID, host, join by Product User ID or join code, and send checksummed payloads. It shows the NAT type, the packet queues and whether each link is direct or relayed. Nothing is spawned; start with Quick Start for a playable scene.

## Requirements

- The Shared sample, imported beside this one.
- PlayEveryWare's EOS plugin, configured as in the [setup guide](https://github.com/maxkratt/nucleus-eos/blob/master/Documentation~/Setup.md). Join codes also need a client policy that allows lobbies, as the predefined Peer2Peer policy does.

## Setup

1. Open `Scenes/HostAndJoin.unity`.
2. To run it in a build, add the scene to the build's scene list.

## Testing it

Run it in the Editor and in a build on the same machine. They need two Product User IDs, so log one in with [Dev Auth](https://github.com/maxkratt/nucleus-eos/blob/master/Documentation~/Setup.md#which-login-to-use) and the other with its Device ID.

1. Choose the same relay setting in both. A peer that forces relays cannot reach one that allows none.
2. Press **Host** in one. Copy its Product User ID, or press **Open a join code**.
3. Enter the ID or the code in the other and press **Join**.
4. Send a payload, or a burst of them. The receiver's events say whether each one arrived intact.

A build can also run without clicking:

| Argument | What it does |
|---|---|
| `-eosDeviceLogin` | Logs in with the Device ID at launch. The other arguments need it. |
| `-eosHost` | Hosts once logged in. |
| `-eosJoin <ID or code>` | Joins that host once logged in. |
| `-eosRelay <0, 1 or 2>` | Allows relays, forces them or disables them. |
| `-eosSendBurst` | Sends a burst of payloads to the host once joined. |

## What to look at

- `EosHostAndJoinSample.TryPrepareTransportAsync`: handing the provider, the relay setting and the queue limit to the transport before each connection.
- `EosHostAndJoinSample.DrawDebug`: reading the NAT type, the packet queues and the connection type.
- `PayloadTestMessage` and `AssemblyInfo.cs`: a message type, and the network bundle its assembly needs.
