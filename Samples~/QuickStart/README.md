# Quick Start

The shortest path to a playable session: one player hosts and reads out a 6 character join code, another types it, and each moves a capsule.

## Requirements

- The Shared sample, imported beside this one.
- PlayEveryWare's EOS plugin, configured as in the [setup guide](https://github.com/maxkratt/nucleus-eos/blob/master/Documentation~/Setup.md), with a client policy that allows lobbies. The predefined Peer2Peer policy does.
- The Universal Render Pipeline, which the materials need.

## Setup

1. Open `Scenes/QuickStart.unity`.
2. Open **Tools > Nucleus** and, on its **Build** tab, run **Rebuild Network Prefab Collection** once, so `QuickStartPlayer` is registered. Do it before making a build.
3. To run it in a build, add the scene to the build's scene list.

## Testing it

The sample logs in with the Device ID on its own. Two instances on one machine share a Device ID, so one of them needs a [Dev Auth](https://github.com/maxkratt/nucleus-eos/blob/master/Documentation~/Setup.md#which-login-to-use) credential:

1. Make a build.
2. In the Editor, enter a credential name in **Dev Auth Credential Name** on the scene's `QuickStartSample` object. The Developer Authentication Tool must be listening on port 8888.
3. Run both. Press **Host** in one and type its join code into the other, then press **Join**.
4. Move each capsule with WASD or the arrow keys and watch it on the other screen. **Leave** ends the session.

Two machines need no credential, since each has its own Device ID.

## What to look at

- `EosQuickStartSample` is the script to copy into a game: the login, hosting, joining by code and leaving. Its login goes through `SampleLogin`, and its panel through `SampleGUI`, both in Shared.
- `EosQuickStartSample.PrepareTransportAsync` runs before every host and join, because leaving removes the transport.
- The scene's `NetworkPlayerSpawner` gives each player a capsule.
- `QuickStartPlayer` moves the capsule only on the peer that controls it, and its `NetworkTransform` sends the movement to the rest. The host trusts the positions it is sent.
