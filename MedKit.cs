using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace MedKit;

public sealed class MedKitPlugin : BasePlugin
{
    private const string MedKitWeapon = "weapon_healthshot";
    private const string ZeusWeapon = "weapon_taser";
    private const int MaxHealth = 100;
    private const int NormalHeal = 40;
    private const int ZeusBonusHeal = 70;
    private const int KillStreakReward = 3;

    private readonly Dictionary<ulong, int> _killStreaks = new();

    public override string ModuleName => "MedKit";
    public override string ModuleVersion => "2.0.0";
    public override string ModuleAuthor => "RezTop";
    public override string ModuleDescription => "Triple-kill rewards: MedKit and one-shot Zeus";

    public override void Load(bool hotReload)
    {
        RegisterEventHandler<EventPlayerDeath>(OnPlayerDeath);
        RegisterEventHandler<EventWeaponFire>(OnWeaponFire);
        RegisterListener<Listeners.OnPlayerButtonsChanged>(OnPlayerButtonsChanged);

        Logger.LogInformation("MedKit 2.0.0 loaded: every 3 consecutive kills grants a MedKit and a Zeus.");
    }

    private HookResult OnPlayerDeath(EventPlayerDeath gameEvent, GameEventInfo info)
    {
        var victim = gameEvent.Userid;
        if (victim != null && victim.IsValid)
            _killStreaks.Remove(victim.SteamID);

        var attacker = gameEvent.Attacker;
        if (attacker == null || !attacker.IsValid ||
            (victim != null && victim.IsValid && attacker.SteamID == victim.SteamID))
            return HookResult.Continue;

        var steamId = attacker.SteamID;
        _killStreaks.TryGetValue(steamId, out var streak);
        streak++;
        _killStreaks[steamId] = streak;

        if (streak % KillStreakReward == 0)
            GiveTripleKillReward(attacker, streak);

        return HookResult.Continue;
    }

    private void GiveTripleKillReward(CCSPlayerController player, int streak)
    {
        if (!player.IsValid || !player.PawnIsAlive)
            return;

        var medKitGiven = player.GiveNamedItem(MedKitWeapon) != nint.Zero;
        var alreadyHasZeus = HasWeapon(player, ZeusWeapon);
        var zeusGiven = !alreadyHasZeus && player.GiveNamedItem(ZeusWeapon) != nint.Zero;

        if (medKitGiven)
            player.PrintToChat($"{ChatColors.White}[{ChatColors.Red}MedKit{ChatColors.White}] {ChatColors.Yellow}Тройное убийство! Тебе выдан шприц.");

        if (zeusGiven)
            player.PrintToChat($"{ChatColors.White}[{ChatColors.Red}MedKit{ChatColors.White}] {ChatColors.Yellow}Также выдан Zeus — один выстрел.");
        else if (alreadyHasZeus)
            player.PrintToChat($"{ChatColors.White}[{ChatColors.Red}MedKit{ChatColors.White}] {ChatColors.Yellow}Zeus уже есть в инвентаре, второй не выдан.");

        Logger.LogInformation(
            "MedKit: {Player} reached kill streak {Streak}. MedKit={MedKitGiven}, Zeus={ZeusGiven}, HasZeus={AlreadyHasZeus}",
            player.PlayerName, streak, medKitGiven, zeusGiven, alreadyHasZeus);
    }

    private void OnPlayerButtonsChanged(CCSPlayerController player, PlayerButtons pressed, PlayerButtons released)
    {
        if (!player.IsValid || !player.PawnIsAlive || (pressed & PlayerButtons.Attack) == 0)
            return;

        var pawn = player.PlayerPawn.Value;
        var activeWeapon = pawn?.WeaponServices?.ActiveWeapon.Value;
        if (pawn == null || !pawn.IsValid || activeWeapon == null || !activeWeapon.IsValid ||
            !string.Equals(activeWeapon.DesignerName, MedKitWeapon, StringComparison.OrdinalIgnoreCase))
            return;

        // Remove the healthshot before the game's native healing can run.
        activeWeapon.Remove();

        var healAmount = HasWeapon(player, ZeusWeapon) ? ZeusBonusHeal : NormalHeal;
        var oldHealth = pawn.Health;
        var newHealth = Math.Min(MaxHealth, oldHealth + healAmount);
        var restored = newHealth - oldHealth;

        if (restored > 0)
        {
            pawn.Health = newHealth;
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
        }

        player.PrintToChat(
            $"{ChatColors.White}[{ChatColors.Red}MedKit{ChatColors.White}] {ChatColors.Yellow}Шприц использован: {ChatColors.Green}+{restored} HP{ChatColors.Yellow}. Здоровье: {newHealth}/{MaxHealth}.");
    }

    private HookResult OnWeaponFire(EventWeaponFire gameEvent, GameEventInfo info)
    {
        var firedWeapon = gameEvent.Weapon;
        if (string.IsNullOrWhiteSpace(firedWeapon) ||
            !firedWeapon.Contains("taser", StringComparison.OrdinalIgnoreCase))
            return HookResult.Continue;

        var player = gameEvent.Userid;
        if (player == null || !player.IsValid)
            return HookResult.Continue;

        // Remove the Zeus just after its shot has been processed.
        AddTimer(0.05f, () =>
        {
            if (!player.IsValid)
                return;

            var zeus = FindWeapon(player, ZeusWeapon);
            if (zeus != null && zeus.IsValid)
                zeus.Remove();
        });

        return HookResult.Continue;
    }

    private static bool HasWeapon(CCSPlayerController player, string designerName) =>
        FindWeapon(player, designerName) != null;

    private static CBasePlayerWeapon? FindWeapon(CCSPlayerController player, string designerName)
    {
        if (!player.IsValid)
            return null;

        var pawn = player.PlayerPawn.Value;
        var weapons = pawn?.WeaponServices?.MyWeapons;
        if (weapons == null)
            return null;

        foreach (var handle in weapons)
        {
            var weapon = handle?.Value;
            if (weapon != null && weapon.IsValid &&
                string.Equals(weapon.DesignerName, designerName, StringComparison.OrdinalIgnoreCase))
                return weapon;
        }

        return null;
    }
}
