# Host Migration

A session that outlives its host. When the host hands it over, leaves or crashes, another player takes over the world and the rest reconnect to them.

## Requirements

- **Nucleus Pro.** On Free the sample compiles, but hosting and joining fail.
- The Shared sample, imported beside this one.
- PlayEveryWare's EOS plugin, configured as in the [setup guide](https://github.com/maxkratt/nucleus-eos/blob/master/Documentation~/Setup.md).
- A reachable session directory. The scene uses the public one; see [Host migration](https://github.com/maxkratt/nucleus-eos/blob/master/Documentation~/Setup.md#host-migration) to use your own.
- The Universal Render Pipeline, which the materials need.

## Setup

1. Open `Scenes/HostMigration.unity`.
2. Open **Tools > Nucleus** and, on its **Build** tab, run **Rebuild Network Prefab Collection** once, so `MigrationAvatar` and `MigrationOrbiter` are registered. Do it before making a build.
3. To run it in a build, add the scene to the build's scene list.

## Testing it

Each instance on one machine needs its own login: one can use the Device ID, and the others a [Dev Auth](https://github.com/maxkratt/nucleus-eos/blob/master/Documentation~/Setup.md#which-login-to-use) credential each, with the tool listening on port 8888.

1. Log in on both, then press **Host a new session** on one.
2. Press **Copy ID** and paste the session ID into the other, then press **Join**. The ID stays the same whoever hosts.
3. Move both avatars with WASD or the arrow keys.
4. Press **Hand over hosting**, or close the host. The other player takes over, the cubes carry on circling from where they stood, and every player keeps their avatar.
5. Join again by the same session ID with the player that left. They get their avatar back.

After a host closes or crashes, the others wait for the directory to notice before one of them takes over.

## What to look at

- `EosHostMigrationSample.EnsureWorld`: spawns only what is missing, so a new host keeps the world it was handed.
- `EosHostMigrationSample.EnsureAvatar`: finds a returning player's avatar by its Product User ID and gives them control of it. Connection ids change with the host, so they cannot be used for this.
- `MigrationAvatarComponent`: the replicated controller ID that makes that possible.
- The prefabs' `NetworkTransform` has **Extrapolation Enabled** off. In your own game, turn it off on anything that must hold its place during a handover; left on, moving objects coast in a straight line until the new host takes them over.
