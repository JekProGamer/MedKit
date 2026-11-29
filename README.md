# MedKit

CounterStrikeSharp plugin for CS2.

## Healing aura (1.0.0)

Using the standard `weapon_healthshot` no longer heals the user through the game's native self-heal. Instead, it consumes the shot and activates a green healing aura around the player.

- Aura lifetime: 5 seconds.
- Aura radius: approximately 1 metre (40 Source units by default).
- Other players inside the aura, regardless of team: +6 HP per second.
- Aura owner: +3 HP per second.
- Healing is applied once per second for five pulses.
- Health is capped at 100 HP.
- The aura follows the owner while active.
- The particle effect is a built-in CS2 resource and can be changed in the plugin config.
- The `!medkit` test command remains restricted to `@css/root`.

The old aimed-target teammate healing flow has been replaced by the area aura. Blocked attempts caused by the anti-spam cooldown restore the healthshot after a delay.

## Configuration

CounterStrikeSharp creates the config at:

```
addons/counterstrikesharp/configs/plugins/MedKit/MedKit.json
```

Important settings:

| Setting | Default | Description |
|---|---:|---|
| `ParticleEnabled` | `true` | Enable or disable the aura particle |
| `ParticleEffect` | `particles/lightfountain/wonderinglights.vpcf` | Built-in CS2 particle resource |
| `AuraDurationSeconds` | `5.0` | Particle lifetime |
| `AuraRadiusUnits` | `40.0` | Healing radius in Source units (about 1 metre) |
| `PlayerHealPerSecond` | `6` | HP given to every other player inside the aura |
| `OwnerHealPerSecond` | `3` | HP given to the aura owner |
| `ParticleHeightOffset` | `8.0` | Vertical particle offset |

Anti-spam settings:

- `AntiSpamMaxAttempts`: activations within the configured window before cooldown (default: 5).
- `AntiSpamWindowSeconds`: counting window (default: 3).
- `AntiSpamCooldownSeconds`: cooldown duration (default: 10).

## Build

Requires the .NET SDK compatible with the project's target framework and CounterStrikeSharp.API 1.0.380.

```bash
dotnet restore
dotnet build -c Release
```

Output assembly: `MedKit.dll`.

## Validation

The source has been updated in the repository. It still needs a successful CI/build check and an in-game CS2 server test. In particular, verify the particle resource is visible and that the one-metre radius feels correct on the server; adjust `AuraRadiusUnits` if needed.
