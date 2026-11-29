using Microsoft.Extensions.Logging;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Utils;
using System.Drawing;

namespace MedKit;

public sealed class MedKitPlugin : BasePlugin, IPluginConfig<MedKitConfig>
{
    public MedKitConfig Config { get; set; } = null!;

    private const string HealthshotName = "weapon_healthshot";
    private const int MaxHealth = 100;
    private const float DefaultAuraRadius = 40.0f; // Approximately one metre in Source units.

    private readonly Dictionary<ulong, List<DateTime>> _healAttempts = new();
    private readonly Dictionary<ulong, DateTime> _healCooldowns = new();
    private readonly Dictionary<ulong, (int Count, DateTime CooldownUntil)> _hintMessageLimits = new();
    private readonly HashSet<ulong> _pendingHealthshotRestoreChecks = new();

    private MedKitConfig Settings => Config;

    public override string ModuleName => "MedKit";
    public override string ModuleVersion => "1.0.0";
    public override string ModuleAuthor => "RezTop";
    public override string ModuleDescription => "Green healing aura for all nearby players";

    public void OnConfigParsed(MedKitConfig config) => Config = config;

    public override void Load(bool hotReload)
    {
        AddCommand("css_medkit", "Give yourself a MedKit healthshot (admins only)", (player, _) => OnMedKitCommand(player));
        RegisterListener<Listeners.OnPlayerButtonsChanged>(OnPlayerButtonsChanged);
        RegisterListener<Listeners.OnServerPrecacheResources>(OnServerPrecacheResources);
        RegisterEventHandler<EventItemPickup>(OnHealthshotPickup);
        RegisterEventHandler<EventItemEquip>(OnHealthshotEquip);

        Logger.LogInformation("MedKit 1.0.0 loaded. Healthshot activates a 5-second healing aura.");
    }

    private void OnServerPrecacheResources(ResourceManifest manifest)
    {
        if (Settings.ParticleEnabled && !string.IsNullOrWhiteSpace(Settings.ParticleEffect))
            manifest.AddResource(Settings.ParticleEffect);
    }

    private HookResult OnHealthshotPickup(EventItemPickup gameEvent, GameEventInfo info)
    {
        var player = gameEvent.Userid;
        if (player != null && player.IsValid && IsHealthshotItem(gameEvent.Item))
        {
            PrintMedKitHint(player);
            ScheduleHealthshotLimit(player);
        }
        return HookResult.Continue;
    }

    private HookResult OnHealthshotEquip(EventItemEquip gameEvent, GameEventInfo info)
    {
        var player = gameEvent.Userid;
        if (player != null && player.IsValid && IsHealthshotItem(gameEvent.Item))
        {
            PrintMedKitHint(player);
            ScheduleHealthshotLimit(player);
        }
        return HookResult.Continue;
    }

    private static bool IsHealthshotItem(string item) =>
        !string.IsNullOrWhiteSpace(item) && item.Contains("healthshot", StringComparison.OrdinalIgnoreCase);

    private static List<CBasePlayerWeapon> GetHealthshots(CCSPlayerPawn pawn)
    {
        var result = new List<CBasePlayerWeapon>();
        if (!pawn.IsValid)
            return result;

        var active = pawn.WeaponServices?.ActiveWeapon.Value;
        if (active != null && active.IsValid &&
            string.Equals(active.DesignerName, HealthshotName, StringComparison.OrdinalIgnoreCase))
            result.Add(active);

        var weapons = pawn.WeaponServices?.MyWeapons;
        if (weapons == null)
            return result;

        foreach (var handle in weapons)
        {
            var weapon = handle?.Value;
            if (weapon == null || !weapon.IsValid ||
                !string.Equals(weapon.DesignerName, HealthshotName, StringComparison.OrdinalIgnoreCase))
                continue;

            if (active != null && active.IsValid && weapon.EntityHandle.Raw == active.EntityHandle.Raw)
                continue;

            result.Add(weapon);
        }
        return result;
    }

    private static bool HasHealthshot(CCSPlayerPawn pawn) => GetHealthshots(pawn).Count > 0;

    private static void EnforceOneHealthshot(CCSPlayerPawn pawn)
    {
        var shots = GetHealthshots(pawn);
        for (var i = 1; i < shots.Count; i++)
            if (shots[i].IsValid)
                shots[i].Remove();
    }

    private void OnMedKitCommand(CCSPlayerController? player)
    {
        if (player == null || !player.IsValid)
            return;

        if (!AdminManager.PlayerHasPermissions(player, "@css/root"))
        {
            SendMessage(player, Settings.NoPermissionMessage);
            return;
        }

        if (!player.PawnIsAlive)
        {
            SendMessage(player, Settings.AliveOnlyMessage);
            return;
        }

        var pawn = player.PlayerPawn.Value;
        if (pawn == null || !pawn.IsValid || HasHealthshot(pawn))
            return;

        if (player.GiveNamedItem(HealthshotName) == nint.Zero)
        {
            SendMessage(player, Settings.GiveFailedMessage);
            return;
        }

        ScheduleHealthshotLimit(player);
        PrintMedKitHint(player);
        Logger.LogInformation("MedKit: admin {Player} ({SteamId}) received a test healthshot.",
            player.PlayerName, player.SteamID);
    }

    private void OnPlayerButtonsChanged(CCSPlayerController player, PlayerButtons pressed, PlayerButtons released)
    {
        if (!player.IsValid || !player.PawnIsAlive || (pressed & PlayerButtons.Attack) == 0)
            return;

        var pawn = player.PlayerPawn.Value;
        var activeWeapon = pawn?.WeaponServices?.ActiveWeapon.Value;
        if (pawn == null || !pawn.IsValid || activeWeapon == null || !activeWeapon.IsValid ||
            !string.Equals(activeWeapon.DesignerName, HealthshotName, StringComparison.OrdinalIgnoreCase))
            return;

        // Remove the native healthshot before the game can perform its self-heal.
        activeWeapon.Remove();

        if (_healCooldowns.TryGetValue(player.SteamID, out var cooldownUntil))
        {
            if (DateTime.UtcNow < cooldownUntil)
            {
                SendMessage(player, Settings.AntiSpamMessage,
                    ("COOLDOWN", Settings.AntiSpamCooldownSeconds));
                RestoreHealthshotAfterBlockedUse(player);
                return;
            }

            _healCooldowns.Remove(player.SteamID);
            _healAttempts.Remove(player.SteamID);
        }

        if (RegisterHealAttempt(player))
        {
            SendMessage(player, Settings.AntiSpamMessage,
                ("COOLDOWN", Settings.AntiSpamCooldownSeconds));
            RestoreHealthshotAfterBlockedUse(player);
            return;
        }

        StartHealingAura(player, pawn);
    }

    private void StartHealingAura(CCSPlayerController owner, CCSPlayerPawn ownerPawn)
    {
        if (!owner.IsValid || !owner.PawnIsAlive || !ownerPawn.IsValid || ownerPawn.AbsOrigin == null)
            return;

        SpawnAuraParticle(ownerPawn);
        SendMessage(owner, Settings.SelfUseMessage);

        // Five one-second pulses: other players +6 HP, aura owner +3 HP.
        for (var tick = 1; tick <= 5; tick++)
        {
            var currentTick = tick;
            AddTimer(currentTick, () => ApplyAuraHealing(owner, currentTick));
        }

        Logger.LogInformation("MedKit: {Player} activated a healing aura for 5 seconds.",
            owner.PlayerName);
    }

    private void ApplyAuraHealing(CCSPlayerController owner, int tick)
    {
        if (!owner.IsValid || !owner.PawnIsAlive)
            return;

        var ownerPawn = owner.PlayerPawn.Value;
        var center = ownerPawn?.AbsOrigin;
        if (ownerPawn == null || !ownerPawn.IsValid || center == null)
            return;

        var radius = Math.Clamp(Settings.AuraRadiusUnits, 1.0f, 256.0f);
        var radiusSquared = radius * radius;

        foreach (var target in Utilities.GetPlayers())
        {
            if (target == null || !target.IsValid || !target.PawnIsAlive)
                continue;

            var targetPawn = target.PlayerPawn.Value;
            var position = targetPawn?.AbsOrigin;
            if (targetPawn == null || !targetPawn.IsValid || position == null)
                continue;

            var dx = position.X - center.X;
            var dy = position.Y - center.Y;
            var dz = position.Z - center.Z;
            if (dx * dx + dy * dy + dz * dz > radiusSquared)
                continue;

            var amount = target.SteamID == owner.SteamID
                ? Math.Max(0, Settings.OwnerHealPerSecond)
                : Math.Max(0, Settings.PlayerHealPerSecond);

            var oldHealth = targetPawn.Health;
            var newHealth = Math.Min(MaxHealth, oldHealth + amount);
            if (newHealth <= oldHealth)
                continue;

            targetPawn.Health = newHealth;
            Utilities.SetStateChanged(targetPawn, "CBaseEntity", "m_iHealth");
        }
    }

    private void SpawnAuraParticle(CCSPlayerPawn ownerPawn)
    {
        if (!Settings.ParticleEnabled || !ownerPawn.IsValid ||
            string.IsNullOrWhiteSpace(Settings.ParticleEffect))
            return;

        try
        {
            var particle = Utilities.CreateEntityByName<CParticleSystem>("info_particle_system");
            if (particle == null || !particle.IsValid)
                return;

            var origin = ownerPawn.AbsOrigin;
            if (origin == null)
            {
                particle.Remove();
                return;
            }

            particle.EffectName = Settings.ParticleEffect;
            particle.StartActive = true;
            particle.Tint = Color.FromArgb(70, 255, 110);
            particle.ControlPointEnts[0] = new CHandle<CBaseEntity>(ownerPawn.EntityHandle.Raw);
            particle.Teleport(
                new Vector(origin.X, origin.Y, origin.Z + Settings.ParticleHeightOffset),
                null,
                null);
            particle.DispatchSpawn();

            AddTimer(Math.Clamp(Settings.AuraDurationSeconds, 0.1f, 30.0f) + 0.25f, () =>
            {
                if (particle.IsValid)
                    particle.Remove();
            });
        }
        catch (Exception ex)
        {
            Logger.LogWarning("MedKit: failed to create aura particle: {Error}", ex.Message);
        }
    }

    private bool RegisterHealAttempt(CCSPlayerController player)
    {
        var now = DateTime.UtcNow;
        var steamId = player.SteamID;
        if (!_healAttempts.TryGetValue(steamId, out var attempts))
        {
            attempts = new List<DateTime>();
            _healAttempts[steamId] = attempts;
        }

        attempts.RemoveAll(time => now - time > TimeSpan.FromSeconds(Math.Max(1, Settings.AntiSpamWindowSeconds)));
        attempts.Add(now);

        if (attempts.Count < Math.Max(1, Settings.AntiSpamMaxAttempts))
            return false;

        _healAttempts.Remove(steamId);
        _healCooldowns[steamId] = now + TimeSpan.FromSeconds(Math.Max(1, Settings.AntiSpamCooldownSeconds));
        return true;
    }

    private void RestoreHealthshotAfterBlockedUse(CCSPlayerController player)
    {
        var steamId = player.SteamID;
        if (!_pendingHealthshotRestoreChecks.Add(steamId))
            return;

        AddTimer(5.5f, () =>
        {
            var releaseLockAfterChecks = false;
            try
            {
                if (!player.IsValid || !player.PawnIsAlive)
                    return;

                var pawn = player.PlayerPawn.Value;
                if (pawn == null || !pawn.IsValid)
                    return;

                if (!HasHealthshot(pawn) && player.GiveNamedItem(HealthshotName) == nint.Zero)
                    Logger.LogWarning("MedKit: failed to restore healthshot for {Player} ({SteamId}).",
                        player.PlayerName, steamId);

                ScheduleHealthshotLimit(player);
                AddTimer(2.25f, () => _pendingHealthshotRestoreChecks.Remove(steamId));
                releaseLockAfterChecks = true;
            }
            finally
            {
                if (!releaseLockAfterChecks)
                    _pendingHealthshotRestoreChecks.Remove(steamId);
            }
        });
    }

    private void ScheduleHealthshotLimit(CCSPlayerController player)
    {
        foreach (var delay in new[] { 0.1f, 0.5f, 1f, 2f, 4f, 6f, 8f, 10f, 15f })
        {
            AddTimer(delay, () =>
            {
                if (!player.IsValid || !player.PawnIsAlive)
                    return;
                var pawn = player.PlayerPawn.Value;
                if (pawn != null && pawn.IsValid)
                    EnforceOneHealthshot(pawn);
            });
        }
    }

    private void PrintMedKitHint(CCSPlayerController player) =>
        SendLimitedHint(player, Settings.MedKitHintMessage);

    private void SendLimitedHint(CCSPlayerController player, string message)
    {
        if (!player.IsValid)
            return;

        const int maxHintMessages = 6;
        var cooldown = TimeSpan.FromSeconds(7);
        var steamId = player.SteamID;
        var now = DateTime.UtcNow;
        var state = _hintMessageLimits.TryGetValue(steamId, out var existing)
            ? existing
            : (Count: 0, CooldownUntil: DateTime.MinValue);

        if (state.CooldownUntil > now)
            return;
        if (state.CooldownUntil != DateTime.MinValue)
            state = (0, DateTime.MinValue);

        SendMessage(player, message);
        state.Count++;
        if (state.Count >= maxHintMessages)
            state.CooldownUntil = now + cooldown;
        _hintMessageLimits[steamId] = state;
    }

    private static void SendMessage(CCSPlayerController player, string template,
        params (string Key, object Value)[] values)
    {
        var message = template;
        foreach (var (key, value) in values)
            message = message.Replace("{" + key + "}", value.ToString() ?? string.Empty);

        message = message
            .Replace("{WHITE}", ChatColors.White.ToString())
            .Replace("{RED}", ChatColors.Red.ToString())
            .Replace("{GREEN}", ChatColors.Green.ToString())
            .Replace("{YELLOW}", ChatColors.Yellow.ToString())
            .Replace("{PURPLE}", ChatColors.Purple.ToString())
            .Replace("{GREY}", ChatColors.Grey.ToString());

        player.PrintToChat(message);
    }
}

public sealed class MedKitConfig : BasePluginConfig
{
    public override int Version { get; set; } = 2;

    public int AntiSpamMaxAttempts { get; set; } = 5;
    public int AntiSpamWindowSeconds { get; set; } = 3;
    public int AntiSpamCooldownSeconds { get; set; } = 10;

    public bool ParticleEnabled { get; set; } = true;
    public string ParticleEffect { get; set; } = "particles/lightfountain/wonderinglights.vpcf";
    public float AuraDurationSeconds { get; set; } = 5.0f;
    public float AuraRadiusUnits { get; set; } = 40.0f;
    public int PlayerHealPerSecond { get; set; } = 6;
    public int OwnerHealPerSecond { get; set; } = 3;
    public float ParticleHeightOffset { get; set; } = 8.0f;

    // Color tags: {WHITE}, {RED}, {GREEN}, {YELLOW}, {PURPLE}, {GREY}.
    public string NoPermissionMessage { get; set; } = "{RED}[MedKit] {WHITE}У тебя нет доступа к этой команде.";
    public string AliveOnlyMessage { get; set; } = "{RED}[MedKit] {WHITE}Использовать команду можно только после возрождения.";
    public string GiveFailedMessage { get; set; } = "{RED}[MedKit] {WHITE}Не удалось выдать шприц.";
    public string AntiSpamMessage { get; set; } = "{WHITE}[{PURPLE}MedKit{WHITE}] {RED}Антиспам! {WHITE}Использование заблокировано на {YELLOW}{COOLDOWN} секунд{WHITE}.";
    public string SelfUseMessage { get; set; } = "{WHITE}[{PURPLE}MedKit{WHITE}] {GREEN}Шприц активировал лечебную ауру!";
    public string MedKitHintMessage { get; set; } = "{WHITE}[{PURPLE}MedKit{WHITE}] {WHITE}Используй шприц, чтобы создать лечебную ауру вокруг себя.";
}
