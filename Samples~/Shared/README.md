# Shared

What the other samples have in common. Every other sample needs it imported beside it, and does not compile without it.

## What is in it

- `SampleGUI`: draws the sample panels, scaled up on a phone and kept inside its safe area.
- `UI/EosSampleSkin`: the GUISkin the panels draw with. Clear a sample's **Gui Skin** field for Unity's default look.
- `SampleLogin`: logs in with a Dev Auth credential, or with the Device ID when there is none. Quick Start and Host Migration use it; Host and Join has its own login fields.
- `SampleInput`: reads WASD and the arrow keys, through the Input System or the old Input Manager, whichever the project uses.

## Requirements

- PlayEveryWare's EOS plugin, configured as in the [setup guide](https://github.com/maxkratt/nucleus-eos/blob/master/Documentation~/Setup.md).

There is no scene here and nothing to run on its own.
