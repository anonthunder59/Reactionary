using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Reactionary.Services;

namespace Reactionary.Windows;

public sealed class ConfigWindow : Window, IDisposable
{
    private static readonly Vector4 Green = new(0.35f, 0.85f, 0.45f, 1f);
    private static readonly Vector4 Yellow = new(0.95f, 0.80f, 0.30f, 1f);
    private static readonly Vector4 Red = new(0.90f, 0.40f, 0.40f, 1f);
    private static readonly Vector4 Muted = new(0.65f, 0.65f, 0.65f, 1f);

    private readonly Configuration cfg;
    private readonly EmoteExecutor executor;
    private readonly ReactionEngine engine;
    private string proxSearch = string.Empty, replySearch = string.Empty, feedback = string.Empty;
    private bool feedbackIsError;

    public ConfigWindow(Configuration cfg, EmoteExecutor executor, ReactionEngine engine)
        : base("Reactionary Settings###ReactionaryConfig")
    {
        this.cfg = cfg;
        this.executor = executor;
        this.engine = engine;
        Size = new Vector2(490, 560);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(400, 440), MaximumSize = new Vector2(float.MaxValue, float.MaxValue) };
    }

    public void Dispose() { }

    public override void Draw()
    {
        var changed = false;
        if (ImGui.BeginTabBar("ReactionaryTabs"))
        {
            if (ImGui.BeginTabItem("Proximity Auto-Emote")) { ImGui.Spacing(); DrawProximityTab(ref changed); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("Emote Reply")) { ImGui.Spacing(); DrawReplyTab(ref changed); ImGui.EndTabItem(); }
            ImGui.EndTabBar();
        }

        Section("Shared Settings");
        changed |= ImGui.Checkbox("Skip while mounted", ref cfg.SkipWhileMounted);
        changed |= ImGui.Checkbox("Restore previous target after emoting", ref cfg.RestorePreviousTarget);

        ImGui.Spacing();
        if (ImGui.Button("Reset All Cooldowns")) { engine.ResetCooldowns(); feedback = "All cooldowns cleared."; feedbackIsError = false; }
        if (feedback.Length > 0) { ImGui.SameLine(); ImGui.TextColored(feedbackIsError ? Red : Green, feedback); }
        if (changed) cfg.Save();
    }

    private void DrawProximityTab(ref bool changed)
    {
        changed |= ImGui.Checkbox("Enable Auto-Emote", ref cfg.Enabled);
        ImGui.SameLine();
        DrawStatus(engine.StatusText);

        ImGui.TextColored(Muted, $"Matching players in range: {engine.MatchingPlayersInRangeCount}");
        ImGui.TextColored(Muted, engine.LastReactionElapsedSeconds is { } s && engine.LastReactedPlayerName.Length > 0
            ? $"Last reacted to: {engine.LastReactedPlayerName} ({s:F0}s ago)" : "Last reacted to: None yet");

        Section("Target Filter");
        var raceIdx = (int)cfg.TargetRace;
        if (Combo("Target Race", ref raceIdx, Configuration.RaceNames)) { cfg.TargetRace = (TargetRace)raceIdx; changed = true; }
        var genderIdx = (int)cfg.TargetGender + 1;
        if (Combo("Target Gender", ref genderIdx, Configuration.GenderNames)) { cfg.TargetGender = (TargetGender)(genderIdx - 1); changed = true; }

        Section("Emote Settings");
        changed |= DrawEmoteControls("Select Emote", "Emote Command", "prox", "/pet", ref cfg.EmoteCommand, ref proxSearch);
        changed |= ImGui.Checkbox("Motion Only (no chat message)", ref cfg.MotionOnly);
        if (ImGui.Button("Test Emote on Current Target")) RunTest(cfg.EmoteCommand, cfg.MotionOnly);

        Section("Range & Cooldowns");
        changed |= Slider("Trigger Range (ft)", ref cfg.RangeFeet, 3f, 60f, "%.1f ft");
        ImGui.SameLine();
        ImGui.TextColored(Muted, $"({cfg.RangeYalms:F2} yalms)");
        changed |= Drag("Global Cooldown (s)", ref cfg.GlobalCooldownSeconds, 0.5f, 1f, 60f, "%.1f s");
        changed |= Drag("Per-Player Cooldown (s)", ref cfg.PerPlayerCooldownSeconds, 1f, 5f, 3600f, "%.0f s");
        changed |= ImGui.Checkbox("Wait until player leaves range before re-triggering", ref cfg.RequireLeaveRange);
        ImGui.Spacing();
        changed |= DrawDelayControls("prox", ref cfg.ProximityRandomizeDelay, ref cfg.ProximityDelayMinSeconds, ref cfg.ProximityDelayMaxSeconds);
    }

    private void DrawReplyTab(ref bool changed)
    {
        changed |= ImGui.Checkbox("Enable Emote Reply", ref cfg.ReplyEnabled);
        ImGui.SameLine();
        DrawStatus(engine.ReplyStatusText);

        ImGui.TextColored(Muted, engine.LastReplyElapsedSeconds is { } s && engine.LastRepliedPlayerName.Length > 0
            ? $"Last replied to: {engine.LastRepliedPlayerName} with {engine.LastReplyCommand} ({s:F0}s ago)" : "Last replied to: None yet");

        Section("Reply Emote Selection");
        changed |= ImGui.Checkbox("Reply with same emote if owned", ref cfg.ReplyWithSameEmoteIfOwned);

        if (cfg.ReplyWithSameEmoteIfOwned)
        {
            var fbIdx = (int)cfg.ReplyUnownedBehavior;
            if (Combo("When emote is not owned", ref fbIdx, Configuration.FallbackNames)) { cfg.ReplyUnownedBehavior = (ReplyFallbackBehavior)fbIdx; changed = true; }
        }

        if (!cfg.ReplyWithSameEmoteIfOwned || cfg.ReplyUnownedBehavior == ReplyFallbackBehavior.UseFallbackEmote)
        {
            var label = cfg.ReplyWithSameEmoteIfOwned ? "Fallback Emote" : "Reply Emote";
            changed |= DrawEmoteControls(label, "Reply Emote Command", "reply", "/wave", ref cfg.ReplyFallbackEmoteCommand, ref replySearch);
            if (ImGui.Button("Test Reply Emote on Current Target"))
                RunTest(cfg.ReplyFallbackEmoteCommand, cfg.ReplyMotionMode == ReplyMotionMode.AlwaysMotion);
        }

        Section("Reply Behavior & Cooldowns");
        var modeIdx = (int)cfg.ReplyMotionMode;
        if (Combo("Reply Motion Mode", ref modeIdx, Configuration.MotionModeNames)) { cfg.ReplyMotionMode = (ReplyMotionMode)modeIdx; changed = true; }
        changed |= DrawDelayControls("reply", ref cfg.ReplyRandomizeDelay, ref cfg.ReplyDelayMinSeconds, ref cfg.ReplyDelayMaxSeconds);

        ImGui.Spacing();
        changed |= Slider("Max Reply Range (ft)", ref cfg.ReplyMaxDistanceFeet, 5f, 100f, "%.1f ft");
        ImGui.SameLine();
        ImGui.TextColored(Muted, $"({cfg.ReplyMaxDistanceYalms:F2} yalms)");
        changed |= Drag("Global Reply Cooldown (s)", ref cfg.ReplyGlobalCooldownSeconds, 0.5f, 1f, 60f, "%.1f s");
        changed |= Drag("Per-Player Reply Cooldown (s)", ref cfg.ReplyPerPlayerCooldownSeconds, 1f, 3f, 3600f, "%.0f s");
        changed |= ImGui.Checkbox("Only reply to matching Target Race & Gender", ref cfg.ReplyApplyRaceGenderFilter);
        changed |= ImGui.Checkbox("Ignore incoming motion-only emotes", ref cfg.ReplyIgnoreMotionOnly);
    }

    private bool DrawEmoteControls(string comboLabel, string inputLabel, string id, string example, ref string cmd, ref string search)
    {
        var updated = false;
        ImGui.SetNextItemWidth(280);
        if (ImGui.BeginCombo($"{comboLabel}###combo_{id}", executor.GetPreviewLabel(cmd)))
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint($"##search_{id}", "Search emotes...", ref search, 64);
            ImGui.Separator();

            var filter = search.AsSpan().Trim();
            var emotes = executor.AvailableEmotes;
            for (var i = 0; i < emotes.Length; i++)
            {
                ref readonly var e = ref emotes[i];
                if (filter.Length > 0
                    && e.Name.AsSpan().IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0
                    && e.Command.AsSpan().IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                var selected = string.Equals(e.Command, cmd, StringComparison.OrdinalIgnoreCase);
                ImGui.PushID((int)e.RowId);
                if (ImGui.Selectable(e.Label, selected)) { cmd = e.Command; updated = true; }
                if (selected) ImGui.SetItemDefaultFocus();
                ImGui.PopID();
            }
            ImGui.EndCombo();
        }

        ImGui.SetNextItemWidth(280);
        updated |= ImGui.InputText(inputLabel, ref cmd, 128);
        if (EmoteExecutor.NormalizeEmoteCommand(cmd, false) is null)
            ImGui.TextColored(Red, $"Enter a valid slash command starting with '/' (e.g. {example}).");
        return updated;
    }

    private void RunTest(string rawCommand, bool motionOnly)
    {
        var norm = EmoteExecutor.NormalizeEmoteCommand(rawCommand, motionOnly);
        if (engine.IsPlayerBlockedForManualTest(out var reason)) { feedback = reason; feedbackIsError = true; }
        else if (norm is null) { feedback = "Invalid emote command."; feedbackIsError = true; }
        else if (executor.ExecuteEmoteCommand(rawCommand, motionOnly)) { feedback = $"Executed '{norm}'."; feedbackIsError = false; }
        else { feedback = "Failed to execute emote command."; feedbackIsError = true; }
    }

    private static bool DrawDelayControls(string id, ref bool randomize, ref float min, ref float max)
    {
        var changed = ImGui.Checkbox($"Randomize delay###rand_{id}", ref randomize);
        if (randomize)
        {
            if (Slider($"Min Delay (s)###min_{id}", ref min, 0f, 10f, "%.2f s")) { if (max < min) max = min; changed = true; }
            if (Slider($"Max Delay (s)###max_{id}", ref max, 0f, 10f, "%.2f s")) { if (min > max) min = max; changed = true; }
        }
        else if (Slider($"Delay (s)###fixed_{id}", ref min, 0f, 10f, "%.2f s"))
        {
            if (max < min) max = min;
            changed = true;
        }
        return changed;
    }

    private static void Section(string title) { ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing(); ImGui.TextUnformatted(title); ImGui.Spacing(); }

    private static void DrawStatus(string status)
    {
        var color = status switch { "Active" => Green, "Disabled" or "Hook Failed" => Red, _ when status.StartsWith("Paused", StringComparison.Ordinal) => Yellow, _ => Muted };
        ImGui.TextColored(color, $"[{status}]");
    }

    private static bool Slider(string label, ref float v, float min, float max, string fmt) { ImGui.SetNextItemWidth(200); return ImGui.SliderFloat(label, ref v, min, max, fmt); }

    private static bool Drag(string label, ref float v, float speed, float min, float max, string fmt)
    {
        ImGui.SetNextItemWidth(200);
        if (!ImGui.DragFloat(label, ref v, speed, min, max, fmt)) return false;
        v = Math.Clamp(v, min, max);
        return true;
    }

    private static bool Combo(string label, ref int index, string[] names)
    {
        var updated = false;
        ImGui.SetNextItemWidth(220);
        if (ImGui.BeginCombo(label, (uint)index < (uint)names.Length ? names[index] : names[0]))
        {
            for (var i = 0; i < names.Length; i++)
            {
                var sel = i == index;
                if (ImGui.Selectable(names[i], sel)) { index = i; updated = true; }
                if (sel) ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        return updated;
    }
}
