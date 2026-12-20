using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;

namespace Reactionary.Services;

public sealed class ReactionEngine : IDisposable
{
    private static readonly TimeSpan ScanInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan RestoreTargetDelay = TimeSpan.FromMilliseconds(150);
    private const float LeaveRangeHysteresisYalms = 1.0f;

    private static readonly ConditionFlag[] BlockingConditionFlags =
    [
        ConditionFlag.BetweenAreas,
        ConditionFlag.BetweenAreas51,
        ConditionFlag.WatchingCutscene,
        ConditionFlag.WatchingCutscene78,
        ConditionFlag.OccupiedInCutSceneEvent,
        ConditionFlag.OccupiedInQuestEvent,
        ConditionFlag.OccupiedInEvent,
        ConditionFlag.OccupiedSummoningBell,
        ConditionFlag.Occupied33,
        ConditionFlag.Occupied39,
        ConditionFlag.Crafting,
        ConditionFlag.PreparingToCraft,
        ConditionFlag.ExecutingCraftingAction,
        ConditionFlag.Gathering,
        ConditionFlag.ExecutingGatheringAction,
        ConditionFlag.Unconscious,
        ConditionFlag.BeingMoved,
        ConditionFlag.LoggingOut,
    ];

    private static readonly ConditionFlag[] MountedConditionFlags =
    [
        ConditionFlag.Mounted,
        ConditionFlag.RidingPillion,
        ConditionFlag.Mounting,
        ConditionFlag.Mounting71,
    ];

    private sealed class PlayerTrackingState
    {
        public DateTime LastReactedUtc { get; set; }
        public bool StillInRange { get; set; }
    }

    private readonly Configuration configuration;
    private readonly EmoteExecutor emoteExecutor;
    private readonly IFramework framework;
    private readonly IObjectTable objectTable;
    private readonly ITargetManager targetManager;
    private readonly ICondition condition;
    private readonly IClientState clientState;
    private readonly IPluginLog log;

    private readonly Dictionary<uint, PlayerTrackingState> trackedPlayers = [];
    private DateTime lastScanUtc = DateTime.MinValue;
    private DateTime lastGlobalReactionUtc = DateTime.MinValue;

    private PendingTargetRestore? pendingRestore;

    private readonly record struct PendingTargetRestore(
        DateTime RestoreAtUtc,
        uint ReactedTargetEntityId,
        uint PreviousTargetEntityId);

    public string StatusText { get; private set; } = "Initializing";
    public string LastReactedPlayerName { get; private set; } = string.Empty;
    public DateTime? LastReactionUtc { get; private set; }
    public int MatchingPlayersInRangeCount { get; private set; }

    public ReactionEngine(
        Configuration configuration,
        EmoteExecutor emoteExecutor,
        IFramework framework,
        IObjectTable objectTable,
        ITargetManager targetManager,
        ICondition condition,
        IClientState clientState,
        IPluginLog log)
    {
        this.configuration = configuration;
        this.emoteExecutor = emoteExecutor;
        this.framework = framework;
        this.objectTable = objectTable;
        this.targetManager = targetManager;
        this.condition = condition;
        this.clientState = clientState;
        this.log = log;

        this.framework.Update += OnFrameworkUpdate;
        this.clientState.TerritoryChanged += OnTerritoryChanged;
    }

    public void ResetCooldowns()
    {
        trackedPlayers.Clear();
        lastGlobalReactionUtc = DateTime.MinValue;
        pendingRestore = null;
        log.Debug("Cleared all Reactionary cooldowns.");
    }

    public bool IsPlayerBlockedForManualTest(out string reason)
    {
        var localPlayer = objectTable.LocalPlayer;
        if (localPlayer is null)
        {
            reason = "Not logged in.";
            return true;
        }

        if (localPlayer.CurrentHp == 0)
        {
            reason = "Character is incapacitated.";
            return true;
        }

        if (condition[ConditionFlag.InCombat])
        {
            reason = "Cannot emote while in combat.";
            return true;
        }

        reason = string.Empty;
        return false;
    }

    private void OnTerritoryChanged(uint territoryId)
    {
        trackedPlayers.Clear();
        pendingRestore = null;
        MatchingPlayersInRangeCount = 0;
    }

    private void OnFrameworkUpdate(IFramework frameworkService)
    {
        var now = DateTime.UtcNow;

        ProcessPendingTargetRestore(now);

        if (now - lastScanUtc < ScanInterval)
            return;

        lastScanUtc = now;

        if (!CanReactNow(out var localPlayer, out var status))
        {
            StatusText = status;
            MatchingPlayersInRangeCount = 0;
            return;
        }

        StatusText = "Active";
        ScanAndReact(localPlayer!, now);
    }

    private void ProcessPendingTargetRestore(DateTime now)
    {
        if (pendingRestore is not { } restore)
            return;

        if (now < restore.RestoreAtUtc)
            return;

        pendingRestore = null;

        // Only restore if the user hasn't manually switched away from the player we targeted.
        if (targetManager.Target?.EntityId != restore.ReactedTargetEntityId)
            return;

        IGameObject? previousObj = null;
        if (restore.PreviousTargetEntityId != 0)
        {
            previousObj = objectTable.SearchByEntityId(restore.PreviousTargetEntityId);
        }

        targetManager.Target = previousObj;
    }

    private bool CanReactNow(out IPlayerCharacter? localPlayer, out string status)
    {
        localPlayer = null;

        if (!configuration.Enabled)
        {
            status = "Disabled";
            return false;
        }

        localPlayer = objectTable.LocalPlayer;
        if (localPlayer is null)
        {
            status = "Not Logged In";
            return false;
        }

        if (localPlayer.CurrentHp == 0 || condition[ConditionFlag.Unconscious])
        {
            status = "Paused (Unconscious)";
            return false;
        }

        if (condition[ConditionFlag.InCombat])
        {
            status = "Paused (In Combat)";
            return false;
        }

        if (localPlayer.IsCasting)
        {
            status = "Paused (Casting)";
            return false;
        }

        foreach (var flag in BlockingConditionFlags)
        {
            if (condition[flag])
            {
                status = "Paused (Busy)";
                return false;
            }
        }

        if (configuration.SkipWhileMounted)
        {
            foreach (var flag in MountedConditionFlags)
            {
                if (condition[flag])
                {
                    status = "Paused (Mounted)";
                    return false;
                }
            }
        }

        status = "Active";
        return true;
    }

    private void ScanAndReact(IPlayerCharacter localPlayer, DateTime now)
    {
        var triggerRangeYalms = MathF.Max(0.5f, configuration.RangeYalms);
        var leaveRangeYalms = triggerRangeYalms + LeaveRangeHysteresisYalms;
        var globalCooldown = TimeSpan.FromSeconds(MathF.Max(0f, configuration.GlobalCooldownSeconds));
        var perPlayerCooldown = TimeSpan.FromSeconds(MathF.Max(0f, configuration.PerPlayerCooldownSeconds));
        var canFireGlobal = (now - lastGlobalReactionUtc) >= globalCooldown;

        var seenEntityIds = new HashSet<uint>();
        var matchingCount = 0;

        IPlayerCharacter? bestCandidate = null;
        var bestDistance = float.MaxValue;

        foreach (var gameObject in objectTable)
        {
            if (gameObject is not IPlayerCharacter player)
                continue;

            if (player.EntityId == localPlayer.EntityId)
                continue;

            if (!player.IsTargetable || player.CurrentHp == 0)
                continue;

            if (!MatchesFilter(player))
                continue;

            var distance = Vector3.Distance(localPlayer.Position, player.Position);
            seenEntityIds.Add(player.EntityId);

            var hasTracking = trackedPlayers.TryGetValue(player.EntityId, out var tracking);
            if (hasTracking && tracking!.StillInRange && distance > leaveRangeYalms)
            {
                tracking.StillInRange = false;
            }

            if (distance > triggerRangeYalms)
                continue;

            matchingCount++;

            if (!canFireGlobal)
                continue;

            if (hasTracking)
            {
                if (configuration.RequireLeaveRange && tracking!.StillInRange)
                    continue;

                if ((now - tracking!.LastReactedUtc) < perPlayerCooldown)
                    continue;
            }

            if (distance < bestDistance)
            {
                bestDistance = distance;
                bestCandidate = player;
            }
        }

        // Clear StillInRange for players who are no longer visible in the object table.
        foreach (var (entityId, tracking) in trackedPlayers)
        {
            if (tracking.StillInRange && !seenEntityIds.Contains(entityId))
            {
                tracking.StillInRange = false;
            }
        }

        MatchingPlayersInRangeCount = matchingCount;

        if (bestCandidate is null)
            return;

        if (string.IsNullOrWhiteSpace(EmoteExecutor.NormalizeEmoteCommand(configuration.EmoteCommand, configuration.MotionOnly)))
        {
            StatusText = "Paused (Invalid Emote)";
            return;
        }

        var previousTargetEntityId = targetManager.Target?.EntityId ?? 0;
        var reactedTargetEntityId = bestCandidate.EntityId;
        var targetName = bestCandidate.Name.TextValue;

        targetManager.Target = bestCandidate;

        if (emoteExecutor.ExecuteEmoteCommand(configuration.EmoteCommand, configuration.MotionOnly))
        {
            lastGlobalReactionUtc = now;
            LastReactedPlayerName = targetName;
            LastReactionUtc = now;

            if (!trackedPlayers.TryGetValue(reactedTargetEntityId, out var state))
            {
                state = new PlayerTrackingState();
                trackedPlayers[reactedTargetEntityId] = state;
            }

            state.LastReactedUtc = now;
            state.StillInRange = true;

            if (configuration.RestorePreviousTarget && previousTargetEntityId != reactedTargetEntityId)
            {
                pendingRestore = new PendingTargetRestore(
                    now + RestoreTargetDelay,
                    reactedTargetEntityId,
                    previousTargetEntityId);
            }

            log.Debug($"Reacted to {targetName} ({bestDistance * 3.0f:F1} ft) with '{configuration.EmoteCommand}'.");
        }
    }

    private bool MatchesFilter(IPlayerCharacter player)
    {
        var customize = player.Customize;
        const int raceIndex = (int)CustomizeIndex.Race;
        const int genderIndex = (int)CustomizeIndex.Gender;

        if (customize.Length <= Math.Max(raceIndex, genderIndex))
            return false;

        if (configuration.TargetRace != TargetRace.Any)
        {
            if (customize[raceIndex] != (byte)configuration.TargetRace)
                return false;
        }

        if (configuration.TargetGender != TargetGender.Any)
        {
            if (customize[genderIndex] != (byte)configuration.TargetGender)
                return false;
        }

        return true;
    }

    public void Dispose()
    {
        framework.Update -= OnFrameworkUpdate;
        clientState.TerritoryChanged -= OnTerritoryChanged;
        trackedPlayers.Clear();
        pendingRestore = null;
    }
}
