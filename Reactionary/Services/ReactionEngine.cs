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
    private const int RestoreTargetMinDelayMs = 150;
    private const int RestoreTargetMaxDelayMs = 350;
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

    private readonly record struct PendingTargetRestore(
        DateTime RestoreAtUtc,
        uint ReactedTargetEntityId,
        uint PreviousTargetEntityId);

    private readonly record struct PendingReply(
        uint SenderEntityId,
        uint EmoteId,
        bool WasMotionOnly,
        DateTime ExecuteAtUtc);

    private readonly record struct PendingProximityReaction(
        uint TargetEntityId,
        DateTime ExecuteAtUtc);

    private readonly Configuration configuration;
    private readonly EmoteExecutor emoteExecutor;
    private readonly EmoteListener emoteListener;
    private readonly IFramework framework;
    private readonly IObjectTable objectTable;
    private readonly ITargetManager targetManager;
    private readonly ICondition condition;
    private readonly IClientState clientState;
    private readonly IPluginLog log;

    private readonly Dictionary<uint, PlayerTrackingState> trackedPlayers = [];
    private readonly Dictionary<uint, DateTime> replyPlayerCooldowns = [];
    private readonly List<PendingReply> pendingReplies = [];

    private DateTime lastScanUtc = DateTime.MinValue;
    private DateTime lastGlobalReactionUtc = DateTime.MinValue;
    private DateTime lastReplyGlobalUtc = DateTime.MinValue;

    private PendingTargetRestore? pendingRestore;
    private PendingProximityReaction? pendingProximity;

    public string StatusText { get; private set; } = "Initializing";
    public string LastReactedPlayerName { get; private set; } = string.Empty;
    public DateTime? LastReactionUtc { get; private set; }
    public int MatchingPlayersInRangeCount { get; private set; }

    public string ReplyStatusText { get; private set; } = "Initializing";
    public string LastRepliedPlayerName { get; private set; } = string.Empty;
    public string LastReplyCommand { get; private set; } = string.Empty;
    public DateTime? LastReplyUtc { get; private set; }

    public ReactionEngine(
        Configuration configuration,
        EmoteExecutor emoteExecutor,
        EmoteListener emoteListener,
        IFramework framework,
        IObjectTable objectTable,
        ITargetManager targetManager,
        ICondition condition,
        IClientState clientState,
        IPluginLog log)
    {
        this.configuration = configuration;
        this.emoteExecutor = emoteExecutor;
        this.emoteListener = emoteListener;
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
        replyPlayerCooldowns.Clear();
        pendingReplies.Clear();
        pendingProximity = null;
        lastGlobalReactionUtc = DateTime.MinValue;
        lastReplyGlobalUtc = DateTime.MinValue;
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
        replyPlayerCooldowns.Clear();
        pendingReplies.Clear();
        pendingProximity = null;
        pendingRestore = null;
        MatchingPlayersInRangeCount = 0;
    }

    private void OnFrameworkUpdate(IFramework frameworkService)
    {
        var now = DateTime.UtcNow;

        ProcessPendingTargetRestore(now);
        DrainIncomingEmotes();
        ProcessPendingReplies(now);
        ProcessPendingProximityReaction(now);

        if (now - lastScanUtc < ScanInterval)
            return;

        lastScanUtc = now;

        var playerAvailable = IsPlayerAvailableToEmote(out var localPlayer, out var availabilityStatus);

        UpdateReplyStatus(playerAvailable, availabilityStatus);

        if (!configuration.Enabled)
        {
            pendingProximity = null;
            StatusText = "Disabled";
            MatchingPlayersInRangeCount = 0;
            return;
        }

        if (!playerAvailable)
        {
            pendingProximity = null;
            StatusText = availabilityStatus;
            MatchingPlayersInRangeCount = 0;
            return;
        }

        StatusText = "Active";
        ScanAndReact(localPlayer!, now);
    }

    private static TimeSpan ComputeDelay(bool randomize, float minSeconds, float maxSeconds)
    {
        var min = Math.Clamp(minSeconds, 0f, 30f);
        var max = Math.Clamp(maxSeconds, 0f, 30f);
        if (!randomize || max <= min)
            return TimeSpan.FromSeconds(min);

        return TimeSpan.FromSeconds(min + (Random.Shared.NextDouble() * (max - min)));
    }

    private static TimeSpan GetRestoreTargetDelay()
    {
        return TimeSpan.FromMilliseconds(Random.Shared.Next(RestoreTargetMinDelayMs, RestoreTargetMaxDelayMs + 1));
    }

    private void UpdateReplyStatus(bool playerAvailable, string availabilityStatus)
    {
        if (!emoteListener.IsHookActive)
        {
            ReplyStatusText = "Hook Failed";
            return;
        }

        if (!configuration.ReplyEnabled)
        {
            ReplyStatusText = "Disabled";
            return;
        }

        ReplyStatusText = playerAvailable ? "Active" : availabilityStatus;
    }

    private void DrainIncomingEmotes()
    {
        while (emoteListener.TryDequeue(out var incoming))
        {
            if (!configuration.ReplyEnabled)
                continue;

            if (configuration.ReplyIgnoreMotionOnly && incoming.WasMotionOnly)
                continue;

            var delay = ComputeDelay(
                configuration.ReplyRandomizeDelay,
                configuration.ReplyDelayMinSeconds,
                configuration.ReplyDelayMaxSeconds);
            var pending = new PendingReply(
                incoming.SenderEntityId,
                incoming.EmoteId,
                incoming.WasMotionOnly,
                incoming.ReceivedUtc + delay);

            var existingIndex = pendingReplies.FindIndex(p => p.SenderEntityId == incoming.SenderEntityId);
            if (existingIndex >= 0)
            {
                pendingReplies[existingIndex] = pending;
            }
            else
            {
                pendingReplies.Add(pending);
            }
        }
    }

    private void ProcessPendingReplies(DateTime now)
    {
        if (pendingReplies.Count == 0)
            return;

        for (var i = pendingReplies.Count - 1; i >= 0; i--)
        {
            var pending = pendingReplies[i];
            if (now < pending.ExecuteAtUtc)
                continue;

            pendingReplies.RemoveAt(i);

            if (!configuration.ReplyEnabled)
                continue;

            if (!IsPlayerAvailableToEmote(out var localPlayer, out _))
                continue;

            var globalCooldown = TimeSpan.FromSeconds(MathF.Max(0f, configuration.ReplyGlobalCooldownSeconds));
            if ((now - lastReplyGlobalUtc) < globalCooldown)
                continue;

            var perPlayerCooldown = TimeSpan.FromSeconds(MathF.Max(0f, configuration.ReplyPerPlayerCooldownSeconds));
            if (replyPlayerCooldowns.TryGetValue(pending.SenderEntityId, out var lastPlayerReplyUtc)
                && (now - lastPlayerReplyUtc) < perPlayerCooldown)
            {
                continue;
            }

            if (objectTable.SearchByEntityId(pending.SenderEntityId) is not IPlayerCharacter sender)
                continue;

            if (sender.EntityId == localPlayer!.EntityId || !sender.IsTargetable || sender.CurrentHp == 0)
                continue;

            var maxDistanceYalms = MathF.Max(1.0f, configuration.ReplyMaxDistanceYalms);
            var distance = Vector3.Distance(localPlayer.Position, sender.Position);
            if (distance > maxDistanceYalms)
                continue;

            if (configuration.ReplyApplyRaceGenderFilter && !MatchesFilter(sender))
                continue;

            var replyCommand = ResolveReplyCommand(pending.EmoteId, out var usedSameEmote);
            if (replyCommand is null)
                continue;

            var motionOnly = configuration.ReplyMotionMode switch
            {
                ReplyMotionMode.MatchSender => pending.WasMotionOnly,
                ReplyMotionMode.AlwaysMotion => true,
                ReplyMotionMode.NeverMotion => false,
                _ => pending.WasMotionOnly,
            };

            var previousTargetEntityId = targetManager.Target?.EntityId ?? 0;
            var senderEntityId = sender.EntityId;
            var senderName = sender.Name.TextValue;

            targetManager.Target = sender;

            if (emoteExecutor.ExecuteEmoteCommand(replyCommand, motionOnly))
            {
                lastReplyGlobalUtc = now;
                replyPlayerCooldowns[senderEntityId] = now;
                LastRepliedPlayerName = senderName;
                LastReplyCommand = EmoteExecutor.NormalizeEmoteCommand(replyCommand, motionOnly) ?? replyCommand;
                LastReplyUtc = now;

                if (configuration.RestorePreviousTarget && previousTargetEntityId != senderEntityId)
                {
                    pendingRestore = new PendingTargetRestore(
                        now + GetRestoreTargetDelay(),
                        senderEntityId,
                        previousTargetEntityId);
                }

                log.Debug($"Replied to {senderName} (emoteId={pending.EmoteId}, same={usedSameEmote}) with '{LastReplyCommand}'.");
                // Fire at most one reply per framework tick.
                return;
            }
        }
    }

    private string? ResolveReplyCommand(uint rawEmoteId, out bool usedSameEmote)
    {
        usedSameEmote = false;

        if (configuration.ReplyWithSameEmoteIfOwned)
        {
            if (emoteExecutor.TryResolvePlayableEmote(rawEmoteId, out var entry, out var emoteRow)
                && emoteExecutor.IsEmoteOwned(emoteRow))
            {
                usedSameEmote = true;
                return entry.Command;
            }

            if (configuration.ReplyUnownedBehavior == ReplyFallbackBehavior.DoNotReply)
                return null;
        }

        return EmoteExecutor.NormalizeEmoteCommand(configuration.ReplyFallbackEmoteCommand, motionOnly: false) is null
            ? null
            : configuration.ReplyFallbackEmoteCommand;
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

    private bool IsPlayerAvailableToEmote(out IPlayerCharacter? localPlayer, out string status)
    {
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

        if (pendingProximity is { } existingPending)
        {
            if (!seenEntityIds.Contains(existingPending.TargetEntityId))
            {
                pendingProximity = null;
            }
            else if (objectTable.SearchByEntityId(existingPending.TargetEntityId) is IPlayerCharacter pendingPlayer
                && Vector3.Distance(localPlayer.Position, pendingPlayer.Position) <= triggerRangeYalms)
            {
                return;
            }
            else
            {
                pendingProximity = null;
            }
        }

        if (bestCandidate is null)
            return;

        if (string.IsNullOrWhiteSpace(EmoteExecutor.NormalizeEmoteCommand(configuration.EmoteCommand, configuration.MotionOnly)))
        {
            StatusText = "Paused (Invalid Emote)";
            return;
        }

        var delay = ComputeDelay(
            configuration.ProximityRandomizeDelay,
            configuration.ProximityDelayMinSeconds,
            configuration.ProximityDelayMaxSeconds);

        if (delay <= TimeSpan.Zero)
        {
            ExecuteProximityReaction(bestCandidate, bestDistance, now);
        }
        else
        {
            pendingProximity = new PendingProximityReaction(bestCandidate.EntityId, now + delay);
            log.Debug($"Scheduled reaction to {bestCandidate.Name.TextValue} in {delay.TotalSeconds:F2}s.");
        }
    }

    private void ProcessPendingProximityReaction(DateTime now)
    {
        if (pendingProximity is not { } pending)
            return;

        if (!configuration.Enabled || !IsPlayerAvailableToEmote(out var localPlayer, out _))
        {
            pendingProximity = null;
            return;
        }

        if (now < pending.ExecuteAtUtc)
            return;

        pendingProximity = null;

        var globalCooldown = TimeSpan.FromSeconds(MathF.Max(0f, configuration.GlobalCooldownSeconds));
        if ((now - lastGlobalReactionUtc) < globalCooldown)
            return;

        if (objectTable.SearchByEntityId(pending.TargetEntityId) is not IPlayerCharacter candidate)
            return;

        if (candidate.EntityId == localPlayer!.EntityId || !candidate.IsTargetable || candidate.CurrentHp == 0)
            return;

        if (!MatchesFilter(candidate))
            return;

        var distance = Vector3.Distance(localPlayer.Position, candidate.Position);
        var triggerRangeYalms = MathF.Max(0.5f, configuration.RangeYalms);
        if (distance > triggerRangeYalms)
            return;

        if (trackedPlayers.TryGetValue(candidate.EntityId, out var tracking))
        {
            var perPlayerCooldown = TimeSpan.FromSeconds(MathF.Max(0f, configuration.PerPlayerCooldownSeconds));
            if (configuration.RequireLeaveRange && tracking.StillInRange)
                return;

            if ((now - tracking.LastReactedUtc) < perPlayerCooldown)
                return;
        }

        if (string.IsNullOrWhiteSpace(EmoteExecutor.NormalizeEmoteCommand(configuration.EmoteCommand, configuration.MotionOnly)))
        {
            StatusText = "Paused (Invalid Emote)";
            return;
        }

        ExecuteProximityReaction(candidate, distance, now);
    }

    private void ExecuteProximityReaction(IPlayerCharacter candidate, float distanceYalms, DateTime now)
    {
        var previousTargetEntityId = targetManager.Target?.EntityId ?? 0;
        var reactedTargetEntityId = candidate.EntityId;
        var targetName = candidate.Name.TextValue;

        targetManager.Target = candidate;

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
                    now + GetRestoreTargetDelay(),
                    reactedTargetEntityId,
                    previousTargetEntityId);
            }

            log.Debug($"Reacted to {targetName} ({distanceYalms * 3.0f:F1} ft) with '{configuration.EmoteCommand}'.");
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
        replyPlayerCooldowns.Clear();
        pendingReplies.Clear();
        pendingProximity = null;
        pendingRestore = null;
    }
}
