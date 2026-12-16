# MedKit 2.0.0

CounterStrikeSharp plugin for CS2 Deathmatch.

## Mechanics

- Every 3 consecutive player kills grants one MedKit healthshot and one Zeus.
- Rewards repeat at kill-streak milestones 3, 6, 9, 12, etc.
- A death resets the player's kill streak.
- A MedKit is consumed on use and restores up to 40 HP.
- If the player has a Zeus in their inventory when using the MedKit, it restores up to 70 HP instead.
- Health is always capped at 100 HP; the actual amount restored can be lower when the player is close to full health.
- Zeus is a one-shot item and is removed after it fires.
- A second Zeus is not added while the player already has one in their inventory.

The plugin no longer contains the old healing aura, particle effects, anti-spam counters, or the admin test command.

## Build

Requires .NET 10 SDK and CounterStrikeSharp.API 1.0.380.

```bash
dotnet restore
dotnet build -c Release
```

Output assembly: `MedKit.dll`.

## Install

Copy `MedKit.dll` into the CounterStrikeSharp plugins directory and restart/reload the plugin. Back up the current DLL before replacing it on a live server.

## Testing checklist

1. Get 3 kills without dying: receive a healthshot and Zeus.
2. Get 3 more kills without dying: receive another healthshot; receive another Zeus only if the previous one is no longer in inventory.
3. Use a healthshot without a Zeus: restore at most 40 HP.
4. Use a healthshot while carrying a Zeus: restore at most 70 HP.
5. Fire the Zeus once: it should be removed.
6. Die before reaching the next 3-kill milestone: streak resets.
