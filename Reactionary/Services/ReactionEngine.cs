using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Common.Math;

namespace Reactionary.Services;

public sealed unsafe class ReactionEngine : IDisposable
{
    private const long ScanIntervalMs = 250;
    private const float LeaveRangeHysteresisYalms = 1f;
    private const ulong InvalidGameObjectId = 0xE0000000UL;

    private struct TrackState { public long LastReactedMs; public uint LastSeenEpoch; public bool StillInRange; }
    private readonly record struct ReplyItem(uint SenderId, uint EmoteId, bool Motion, long TimeMs);
    private readonly record struct PendingProximity(uint TargetId, long ExecuteAtMs);
    private readonly record struct PendingRestore(long RestoreAtMs, uint ReactedEntityId, GameObjectId PrevObjectId);

    private readonly Configuration cfg;
    private readonly EmoteExecutor executor;
    private readonly IFramework framework;
    private readonly IClientState clientState;
    private readonly IPluginLog log;

    private readonly Dictionary<uint, TrackState> tracked = [];
    private readonly List<uint> inRangeKeys = [];
    private readonly Dictionary<uint, long> replyCooldowns = [];
    private readonly List<ReplyItem> pendingReplies = [];
    private readonly ReplyItem[] ring = new ReplyItem[32];
    private readonly object ringLock = new();

    private Hook<EmoteController.Delegates.PlayEmote>? playEmoteHook;
    private int ringHead, ringCount;
    private uint scanEpoch;
    private long nextScanMs, lastGlobalMs = long.MinValue / 2, lastReplyGlobalMs = long.MinValue / 2;
    private long lastReactionMs = -1, lastReplyMs = -1;
    private PendingRestore? pendingRestore;
    private PendingProximity? pendingProximity;

    public bool IsHookActive { get; private set; }
    public string StatusText { get; private set; } = "Initializing";
    public string LastReactedPlayerName { get; private set; } = string.Empty;
    public int MatchingPlayersInRangeCount { get; private set; }
    public string ReplyStatusText { get; private set; } = "Initializing";
    public string LastRepliedPlayerName { get; private set; } = string.Empty;
    public string LastReplyCommand { get; private set; } = string.Empty;
    public double? LastReactionElapsedSeconds => lastReactionMs < 0 ? null : (Environment.TickCount64 - lastReactionMs) / 1000.0;
    public double? LastReplyElapsedSeconds => lastReplyMs < 0 ? null : (Environment.TickCount64 - lastReplyMs) / 1000.0;

    public ReactionEngine(Configuration cfg, EmoteExecutor executor, IFramework framework, IClientState clientState, IGameInteropProvider interop, IPluginLog log)
    {
        this.cfg = cfg;
        this.executor = executor;
        this.framework = framework;
        this.clientState = clientState;
        this.log = log;

        try
        {
            var addr = EmoteController.Addresses.PlayEmote.Value;
            if (addr != 0)
            {
                playEmoteHook = interop.HookFromAddress<EmoteController.Delegates.PlayEmote>(addr, OnPlayEmoteDetour);
                playEmoteHook.Enable();
                IsHookActive = true;
            }
        }
        catch (Exception ex) { log.Error(ex, "Failed to hook EmoteController.PlayEmote."); }

        framework.Update += OnUpdate;
        clientState.TerritoryChanged += OnTerritoryChanged;
    }

    public void ResetCooldowns()
    {
        tracked.Clear();
        inRangeKeys.Clear();
        replyCooldowns.Clear();
        pendingReplies.Clear();
        pendingProximity = null;
        pendingRestore = null;
        lastGlobalMs = lastReplyGlobalMs = long.MinValue / 2;
    }

    public bool IsPlayerBlockedForManualTest(out string reason)
    {
        var local = Control.GetLocalPlayer();
        var c = Conditions.Instance();
        if (local is null || c is null) { reason = "Not logged in."; return true; }
        if (local->Health == 0 || c->Dead) { reason = "Character is incapacitated."; return true; }
        if (c->InCombat) { reason = "Cannot emote while in combat."; return true; }
        reason = string.Empty;
        return false;
    }

    private void OnTerritoryChanged(uint _)
    {
        ResetCooldowns();
        MatchingPlayersInRangeCount = 0;
        lock (ringLock) { ringHead = ringCount = 0; }
    }

    private bool OnPlayEmoteDetour(EmoteController* self, uint emoteId, EmoteController.PlayEmoteOption* options)
    {
        var result = playEmoteHook!.Original(self, emoteId, options);
        if (!cfg.ReplyEnabled || self is null || emoteId == 0) return result;

        try
        {
            var owner = self->OwnerObject;
            var local = Control.GetLocalPlayer();
            if (owner is null || local is null || owner->ObjectKind != ObjectKind.Pc || owner->EntityId == 0 || owner->EntityId == local->EntityId)
                return result;

            var targetId = options is not null ? (ulong)options->TargetId : (ulong)self->Target;
            if (targetId == 0 || targetId == InvalidGameObjectId || targetId != (ulong)local->GetGameObjectId())
                return result;

            var ev = new ReplyItem(owner->EntityId, emoteId, options is not null && options->DisableLogMessage, Environment.TickCount64);
            lock (ringLock)
            {
                var tail = (ringHead + ringCount) & 31;
                if (ringCount == 32) ringHead = (ringHead + 1) & 31;
                else ringCount++;
                ring[tail] = ev;
            }
        }
        catch (Exception ex) { log.Error(ex, "Error in PlayEmote detour."); }
        return result;
    }

    private void OnUpdate(IFramework _)
    {
        var now = Environment.TickCount64;
        if (pendingRestore is null && pendingProximity is null && pendingReplies.Count == 0 && Volatile.Read(ref ringCount) == 0 && now < nextScanMs)
            return;

        if (pendingRestore is { } r && now >= r.RestoreAtMs)
        {
            pendingRestore = null;
            var ts = TargetSystem.Instance();
            var cur = ts is not null ? ts->GetHardTarget() : null;
            if (ts is not null && cur is not null && cur->EntityId == r.ReactedEntityId)
            {
                var gom = GameObjectManager.Instance();
                ts->SetHardTarget(r.PrevObjectId.ObjectId != 0 && gom is not null ? gom->Objects.GetObjectByGameObjectId(r.PrevObjectId) : null);
            }
        }

        if (Volatile.Read(ref ringCount) > 0) DrainRing();
        if (pendingReplies.Count > 0) ProcessPendingReplies(now);
        if (pendingProximity is not null) ProcessPendingProximity(now);
        if (now < nextScanMs) return;

        nextScanMs = now + ScanIntervalMs;
        var available = TryGetAvailableLocalPlayer(out var local, out var pause);
        ReplyStatusText = !IsHookActive ? "Hook Failed" : !cfg.ReplyEnabled ? "Disabled" : available ? "Active" : pause;

        if (!cfg.Enabled || !available)
        {
            pendingProximity = null;
            StatusText = !cfg.Enabled ? "Disabled" : pause;
            MatchingPlayersInRangeCount = 0;
            return;
        }

        StatusText = "Active";
        ScanAndReact(local, now);
    }

    private void DrainRing()
    {
        while (true)
        {
            ReplyItem ev;
            lock (ringLock)
            {
                if (ringCount == 0) return;
                ev = ring[ringHead];
                ringHead = (ringHead + 1) & 31;
                ringCount--;
            }

            if (!cfg.ReplyEnabled || (cfg.ReplyIgnoreMotionOnly && ev.Motion)) continue;
            var item = ev with { TimeMs = ev.TimeMs + ComputeDelayMs(cfg.ReplyRandomizeDelay, cfg.ReplyDelayMinSeconds, cfg.ReplyDelayMaxSeconds) };
            var replaced = false;
            for (var i = 0; i < pendingReplies.Count; i++)
            {
                if (pendingReplies[i].SenderId == ev.SenderId) { pendingReplies[i] = item; replaced = true; break; }
            }
            if (!replaced) pendingReplies.Add(item);
        }
    }

    private void ProcessPendingReplies(long now)
    {
        var cm = CharacterManager.Instance();
        for (var i = pendingReplies.Count - 1; i >= 0; i--)
        {
            var p = pendingReplies[i];
            if (now < p.TimeMs) continue;
            pendingReplies.RemoveAt(i);

            if (!cfg.ReplyEnabled || cm is null || !TryGetAvailableLocalPlayer(out var local, out _)) continue;
            if (now - lastReplyGlobalMs < Ms(cfg.ReplyGlobalCooldownSeconds)) continue;
            if (replyCooldowns.TryGetValue(p.SenderId, out var lastMs) && now - lastMs < Ms(cfg.ReplyPerPlayerCooldownSeconds)) continue;

            var maxRange = MathF.Max(1f, cfg.ReplyMaxDistanceYalms);
            var sender = cm->LookupBattleCharaByEntityId(p.SenderId);
            if (!IsEligibleTarget(local, sender, maxRange * maxRange, cfg.ReplyApplyRaceGenderFilter)) continue;

            var cmd = ResolveReplyCommand(p.EmoteId);
            if (cmd is null) continue;

            var motion = cfg.ReplyMotionMode switch { ReplyMotionMode.AlwaysMotion => true, ReplyMotionMode.NeverMotion => false, _ => p.Motion };
            if (TryTargetAndEmote(sender, cmd, motion, now, out var name))
            {
                lastReplyGlobalMs = lastReplyMs = now;
                replyCooldowns[p.SenderId] = now;
                LastRepliedPlayerName = name;
                LastReplyCommand = EmoteExecutor.NormalizeEmoteCommand(cmd, motion) ?? cmd;
                return;
            }
        }
    }

    private void ProcessPendingProximity(long now)
    {
        if (pendingProximity is not { } p) return;
        if (!cfg.Enabled || !TryGetAvailableLocalPlayer(out var local, out _)) { pendingProximity = null; return; }
        if (now < p.ExecuteAtMs) return;
        pendingProximity = null;

        var cm = CharacterManager.Instance();
        if (cm is null || now - lastGlobalMs < Ms(cfg.GlobalCooldownSeconds)) return;

        var range = MathF.Max(0.5f, cfg.RangeYalms);
        var candidate = cm->LookupBattleCharaByEntityId(p.TargetId);
        if (!IsEligibleTarget(local, candidate, range * range, applyFilter: true)) return;

        ref var st = ref CollectionsMarshal.GetValueRefOrNullRef(tracked, p.TargetId);
        if (!Unsafe.IsNullRef(ref st) && ((cfg.RequireLeaveRange && st.StillInRange) || now - st.LastReactedMs < Ms(cfg.PerPlayerCooldownSeconds)))
            return;

        ExecuteProximity(candidate, now);
    }

    private void ScanAndReact(BattleChara* local, long now)
    {
        var cm = CharacterManager.Instance();
        if (cm is null) return;

        var range = MathF.Max(0.5f, cfg.RangeYalms);
        var rangeSq = range * range;
        var leaveRangeSq = (range + LeaveRangeHysteresisYalms) * (range + LeaveRangeHysteresisYalms);
        var playerCdMs = Ms(cfg.PerPlayerCooldownSeconds);
        var canFireGlobal = now - lastGlobalMs >= Ms(cfg.GlobalCooldownSeconds);
        var epoch = ++scanEpoch;

        var localId = local->EntityId;
        var localPos = local->Position;
        var charas = cm->BattleCharas;
        var count = 0;
        BattleChara* best = null;
        var bestDistSq = float.MaxValue;
        var pendingTargetId = pendingProximity?.TargetId ?? 0;
        var pendingStillInRange = false;

        for (var i = 0; i < charas.Length; i++)
        {
            var c = charas[i].Value;
            if (c is null || c->ObjectKind != ObjectKind.Pc || c->EntityId == localId || c->Health == 0 || !MatchesFilter(c))
                continue;

            var distSq = DistSq(localPos, c->Position);
            var id = c->EntityId;
            ref var st = ref CollectionsMarshal.GetValueRefOrNullRef(tracked, id);
            var hasTrack = !Unsafe.IsNullRef(ref st);
            if (hasTrack)
            {
                st.LastSeenEpoch = epoch;
                if (st.StillInRange && distSq > leaveRangeSq) st.StillInRange = false;
            }

            if (distSq > rangeSq || !c->GetIsTargetable()) continue;

            count++;
            if (id == pendingTargetId) pendingStillInRange = true;
            if (!canFireGlobal) continue;
            if (hasTrack && ((cfg.RequireLeaveRange && st.StillInRange) || now - st.LastReactedMs < playerCdMs)) continue;

            if (distSq < bestDistSq) { bestDistSq = distSq; best = c; }
        }

        for (var i = inRangeKeys.Count - 1; i >= 0; i--)
        {
            ref var st = ref CollectionsMarshal.GetValueRefOrNullRef(tracked, inRangeKeys[i]);
            if (Unsafe.IsNullRef(ref st) || !st.StillInRange || st.LastSeenEpoch != epoch)
            {
                if (!Unsafe.IsNullRef(ref st)) st.StillInRange = false;
                inRangeKeys[i] = inRangeKeys[^1];
                inRangeKeys.RemoveAt(inRangeKeys.Count - 1);
            }
        }

        MatchingPlayersInRangeCount = count;
        if (pendingProximity is not null) { if (pendingStillInRange) return; pendingProximity = null; }
        if (best is null) return;
        if (EmoteExecutor.NormalizeEmoteCommand(cfg.EmoteCommand, cfg.MotionOnly) is null) { StatusText = "Paused (Invalid Emote)"; return; }

        var delayMs = ComputeDelayMs(cfg.ProximityRandomizeDelay, cfg.ProximityDelayMinSeconds, cfg.ProximityDelayMaxSeconds);
        if (delayMs <= 0) ExecuteProximity(best, now);
        else pendingProximity = new PendingProximity(best->EntityId, now + delayMs);
    }

    private void ExecuteProximity(BattleChara* target, long now)
    {
        if (EmoteExecutor.NormalizeEmoteCommand(cfg.EmoteCommand, cfg.MotionOnly) is null) { StatusText = "Paused (Invalid Emote)"; return; }
        if (!TryTargetAndEmote(target, cfg.EmoteCommand, cfg.MotionOnly, now, out var name)) return;

        var id = target->EntityId;
        lastGlobalMs = lastReactionMs = now;
        LastReactedPlayerName = name;

        ref var st = ref CollectionsMarshal.GetValueRefOrAddDefault(tracked, id, out _);
        if (!st.StillInRange) inRangeKeys.Add(id);
        st.LastReactedMs = now;
        st.LastSeenEpoch = scanEpoch;
        st.StillInRange = true;
    }

    private bool TryTargetAndEmote(BattleChara* target, string cmd, bool motionOnly, long now, out string targetName)
    {
        targetName = string.Empty;
        var ts = TargetSystem.Instance();
        if (ts is null) return false;

        var prev = ts->GetHardTarget();
        var prevId = prev is not null ? prev->GetGameObjectId() : default;
        var targetId = target->EntityId;

        ts->SetHardTarget((GameObject*)target);
        if (!executor.ExecuteEmoteCommand(cmd, motionOnly)) return false;

        targetName = target->NameString;
        if (cfg.RestorePreviousTarget && (prev is null || prev->EntityId != targetId))
            pendingRestore = new PendingRestore(now + Random.Shared.Next(150, 351), targetId, prevId);
        return true;
    }

    private string? ResolveReplyCommand(uint rawEmoteId)
    {
        if (cfg.ReplyWithSameEmoteIfOwned)
        {
            if (executor.TryResolvePlayableEmote(rawEmoteId, out var entry, out var row) && executor.IsEmoteOwned(row))
                return entry.Command;
            if (cfg.ReplyUnownedBehavior == ReplyFallbackBehavior.DoNotReply) return null;
        }
        return EmoteExecutor.NormalizeEmoteCommand(cfg.ReplyFallbackEmoteCommand, false) is null ? null : cfg.ReplyFallbackEmoteCommand;
    }

    private bool IsEligibleTarget(BattleChara* local, BattleChara* target, float maxDistSq, bool applyFilter)
        => target is not null && target->ObjectKind == ObjectKind.Pc && target->EntityId != local->EntityId && target->Health != 0
            && (!applyFilter || MatchesFilter(target)) && DistSq(local->Position, target->Position) <= maxDistSq && target->GetIsTargetable();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool MatchesFilter(BattleChara* c)
    {
        ref readonly var cust = ref c->DrawData.CustomizeData;
        return (cfg.TargetRace == TargetRace.Any || cust.Race == (byte)cfg.TargetRace)
            && (cfg.TargetGender == TargetGender.Any || cust.Sex == (byte)cfg.TargetGender);
    }

    private bool TryGetAvailableLocalPlayer(out BattleChara* local, out string status)
    {
        local = Control.GetLocalPlayer();
        var c = Conditions.Instance();
        if (local is null || c is null) { status = "Not Logged In"; return false; }
        if (local->Health == 0 || c->Dead) { status = "Paused (Unconscious)"; return false; }
        if (c->InCombat) { status = "Paused (In Combat)"; return false; }
        if (c->Casting || local->IsCasting) { status = "Paused (Casting)"; return false; }
        if (c->BetweenAreas || c->BetweenAreas51 || c->WatchingCutscene || c->WatchingCutscene78
            || c->OccupiedInCutSceneEvent || c->OccupiedInQuestEvent || c->OccupiedInEvent
            || c->OccupiedSummoningBell || c->Occupied33 || c->Occupied39
            || c->Crafting || c->PreparingToCraft || c->ExecutingCraftingAction
            || c->Gathering || c->ExecutingGatheringAction || c->BeingMoved || c->LoggingOut)
        { status = "Paused (Busy)"; return false; }
        if (cfg.SkipWhileMounted && (c->Mounted || c->RidingPillion || c->Mounting || c->Mounting71))
        { status = "Paused (Mounted)"; return false; }

        status = "Active";
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float DistSq(Vector3 a, Vector3 b) { float dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z; return dx * dx + dy * dy + dz * dz; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long Ms(float seconds) => (long)(MathF.Max(0f, seconds) * 1000f);

    private static long ComputeDelayMs(bool randomize, float minSec, float maxSec)
    {
        var min = Math.Clamp(minSec, 0f, 30f);
        var max = Math.Clamp(maxSec, 0f, 30f);
        return (long)(((!randomize || max <= min) ? min : min + Random.Shared.NextDouble() * (max - min)) * 1000.0);
    }

    public void Dispose()
    {
        framework.Update -= OnUpdate;
        clientState.TerritoryChanged -= OnTerritoryChanged;
        IsHookActive = false;
        playEmoteHook?.Dispose();
        playEmoteHook = null;
        ResetCooldowns();
    }
}
