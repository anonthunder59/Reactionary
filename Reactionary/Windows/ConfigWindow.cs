using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Reactionary.Services;

namespace Reactionary.Windows;

public sealed class ConfigWindow : Window, IDisposable
{
    private static readonly TargetRace[] AllRaces = Enum.GetValues<TargetRace>();
    private static readonly TargetGender[] AllGenders = Enum.GetValues<TargetGender>();
    private static readonly ReplyFallbackBehavior[] AllFallbackBehaviors = Enum.GetValues<ReplyFallbackBehavior>();
    private static readonly ReplyMotionMode[] AllReplyMotionModes = Enum.GetValues<ReplyMotionMode>();

    private static readonly Vector4 ColorGreen = new(0.35f, 0.85f, 0.45f, 1.0f);
    private static readonly Vector4 ColorYellow = new(0.95f, 0.80f, 0.30f, 1.0f);
    private static readonly Vector4 ColorRed = new(0.90f, 0.40f, 0.40f, 1.0f);
    private static readonly Vector4 ColorMuted = new(0.65f, 0.65f, 0.65f, 1.0f);

    private readonly Configuration configuration;
    private readonly EmoteExecutor emoteExecutor;
    private readonly ReactionEngine reactionEngine;

    private string proximityEmoteSearch = string.Empty;
    private string replyEmoteSearch = string.Empty;
    private string testFeedback = string.Empty;
    private bool testFeedbackIsError;

    public ConfigWindow(
        Configuration configuration,
        EmoteExecutor emoteExecutor,
        ReactionEngine reactionEngine)
        : base("Reactionary Settings###ReactionaryConfig")
    {
        this.configuration = configuration;
        this.emoteExecutor = emoteExecutor;
        this.reactionEngine = reactionEngine;

        Size = new Vector2(490, 560);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(400, 440),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    public void Dispose()
    {
    }

    public override void Draw()
    {
        var changed = false;

        if (ImGui.BeginTabBar("ReactionaryTabs"))
        {
            if (ImGui.BeginTabItem("Proximity Auto-Emote"))
            {
                ImGui.Spacing();
                DrawProximityTab(ref changed);
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("Emote Reply"))
            {
                ImGui.Spacing();
                DrawReplyTab(ref changed);
                ImGui.EndTabItem();
            }

            ImGui.EndTabBar();
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        DrawSharedFooter(ref changed);

        if (changed)
        {
            configuration.Save();
        }
    }

    private void DrawProximityTab(ref bool changed)
    {
        var enabled = configuration.Enabled;
        if (ImGui.Checkbox("Enable Auto-Emote", ref enabled))
        {
            configuration.Enabled = enabled;
            changed = true;
        }

        ImGui.SameLine();
        DrawStatusBadge(reactionEngine.StatusText);

        ImGui.TextColored(
            ColorMuted,
            $"Matching players in range: {reactionEngine.MatchingPlayersInRangeCount}");

        if (!string.IsNullOrEmpty(reactionEngine.LastReactedPlayerName) && reactionEngine.LastReactionUtc is { } lastUtc)
        {
            var elapsed = DateTime.UtcNow - lastUtc;
            ImGui.TextColored(
                ColorMuted,
                $"Last reacted to: {reactionEngine.LastReactedPlayerName} ({elapsed.TotalSeconds:F0}s ago)");
        }
        else
        {
            ImGui.TextColored(ColorMuted, "Last reacted to: None yet");
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        ImGui.TextUnformatted("Target Filter");
        ImGui.Spacing();

        ImGui.SetNextItemWidth(220);
        var currentRaceLabel = Configuration.GetRaceDisplayName(configuration.TargetRace);
        if (ImGui.BeginCombo("Target Race", currentRaceLabel))
        {
            foreach (var race in AllRaces)
            {
                var isSelected = race == configuration.TargetRace;
                if (ImGui.Selectable(Configuration.GetRaceDisplayName(race), isSelected))
                {
                    configuration.TargetRace = race;
                    changed = true;
                }

                if (isSelected)
                {
                    ImGui.SetItemDefaultFocus();
                }
            }

            ImGui.EndCombo();
        }

        ImGui.SetNextItemWidth(220);
        var currentGenderLabel = Configuration.GetGenderDisplayName(configuration.TargetGender);
        if (ImGui.BeginCombo("Target Gender", currentGenderLabel))
        {
            foreach (var gender in AllGenders)
            {
                var isSelected = gender == configuration.TargetGender;
                if (ImGui.Selectable(Configuration.GetGenderDisplayName(gender), isSelected))
                {
                    configuration.TargetGender = gender;
                    changed = true;
                }

                if (isSelected)
                {
                    ImGui.SetItemDefaultFocus();
                }
            }

            ImGui.EndCombo();
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        ImGui.TextUnformatted("Emote Settings");
        ImGui.Spacing();

        var command = configuration.EmoteCommand;
        if (DrawEmotePicker("Select Emote", "prox_emote", ref command, ref proximityEmoteSearch))
        {
            configuration.EmoteCommand = command;
            changed = true;
        }

        ImGui.SetNextItemWidth(280);
        if (ImGui.InputText("Emote Command", ref command, 128))
        {
            configuration.EmoteCommand = command;
            changed = true;
        }

        var normalized = EmoteExecutor.NormalizeEmoteCommand(configuration.EmoteCommand, configuration.MotionOnly);
        if (normalized is null)
        {
            ImGui.TextColored(ColorRed, "Enter a valid slash command starting with '/' (e.g. /pet).");
        }

        var motionOnly = configuration.MotionOnly;
        if (ImGui.Checkbox("Motion Only (no chat message)", ref motionOnly))
        {
            configuration.MotionOnly = motionOnly;
            changed = true;
        }

        if (ImGui.Button("Test Emote on Current Target"))
        {
            RunManualTest(configuration.EmoteCommand, configuration.MotionOnly);
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        ImGui.TextUnformatted("Range & Cooldowns");
        ImGui.Spacing();

        var rangeFeet = configuration.RangeFeet;
        ImGui.SetNextItemWidth(200);
        if (ImGui.SliderFloat("Trigger Range (ft)", ref rangeFeet, 3.0f, 60.0f, "%.1f ft"))
        {
            configuration.RangeFeet = rangeFeet;
            changed = true;
        }

        ImGui.SameLine();
        ImGui.TextColored(ColorMuted, $"({rangeFeet / 3.0f:F2} yalms)");

        var globalCooldown = configuration.GlobalCooldownSeconds;
        ImGui.SetNextItemWidth(200);
        if (ImGui.DragFloat("Global Cooldown (s)", ref globalCooldown, 0.5f, 1.0f, 60.0f, "%.1f s"))
        {
            configuration.GlobalCooldownSeconds = Math.Clamp(globalCooldown, 1.0f, 60.0f);
            changed = true;
        }

        var perPlayerCooldown = configuration.PerPlayerCooldownSeconds;
        ImGui.SetNextItemWidth(200);
        if (ImGui.DragFloat("Per-Player Cooldown (s)", ref perPlayerCooldown, 1.0f, 5.0f, 3600.0f, "%.0f s"))
        {
            configuration.PerPlayerCooldownSeconds = Math.Clamp(perPlayerCooldown, 5.0f, 3600.0f);
            changed = true;
        }

        var requireLeaveRange = configuration.RequireLeaveRange;
        if (ImGui.Checkbox("Wait until player leaves range before re-triggering", ref requireLeaveRange))
        {
            configuration.RequireLeaveRange = requireLeaveRange;
            changed = true;
        }

        ImGui.Spacing();
        var proxRandomize = configuration.ProximityRandomizeDelay;
        var proxMin = configuration.ProximityDelayMinSeconds;
        var proxMax = configuration.ProximityDelayMaxSeconds;
        DrawDelayControls("prox", ref proxRandomize, ref proxMin, ref proxMax, 10.0f, ref changed);
        configuration.ProximityRandomizeDelay = proxRandomize;
        configuration.ProximityDelayMinSeconds = proxMin;
        configuration.ProximityDelayMaxSeconds = proxMax;
    }

    private void DrawReplyTab(ref bool changed)
    {
        var replyEnabled = configuration.ReplyEnabled;
        if (ImGui.Checkbox("Enable Emote Reply", ref replyEnabled))
        {
            configuration.ReplyEnabled = replyEnabled;
            changed = true;
        }

        ImGui.SameLine();
        DrawStatusBadge(reactionEngine.ReplyStatusText);

        if (!string.IsNullOrEmpty(reactionEngine.LastRepliedPlayerName) && reactionEngine.LastReplyUtc is { } lastReplyUtc)
        {
            var elapsed = DateTime.UtcNow - lastReplyUtc;
            ImGui.TextColored(
                ColorMuted,
                $"Last replied to: {reactionEngine.LastRepliedPlayerName} with {reactionEngine.LastReplyCommand} ({elapsed.TotalSeconds:F0}s ago)");
        }
        else
        {
            ImGui.TextColored(ColorMuted, "Last replied to: None yet");
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        ImGui.TextUnformatted("Reply Emote Selection");
        ImGui.Spacing();

        var sameEmote = configuration.ReplyWithSameEmoteIfOwned;
        if (ImGui.Checkbox("Reply with same emote if owned", ref sameEmote))
        {
            configuration.ReplyWithSameEmoteIfOwned = sameEmote;
            changed = true;
        }

        if (configuration.ReplyWithSameEmoteIfOwned)
        {
            ImGui.SetNextItemWidth(220);
            var currentFallbackLabel = Configuration.GetReplyFallbackDisplayName(configuration.ReplyUnownedBehavior);
            if (ImGui.BeginCombo("When emote is not owned", currentFallbackLabel))
            {
                foreach (var behavior in AllFallbackBehaviors)
                {
                    var isSelected = behavior == configuration.ReplyUnownedBehavior;
                    if (ImGui.Selectable(Configuration.GetReplyFallbackDisplayName(behavior), isSelected))
                    {
                        configuration.ReplyUnownedBehavior = behavior;
                        changed = true;
                    }

                    if (isSelected)
                    {
                        ImGui.SetItemDefaultFocus();
                    }
                }

                ImGui.EndCombo();
            }
        }

        var showReplyEmotePicker = !configuration.ReplyWithSameEmoteIfOwned
            || configuration.ReplyUnownedBehavior == ReplyFallbackBehavior.UseFallbackEmote;

        if (showReplyEmotePicker)
        {
            var pickerLabel = configuration.ReplyWithSameEmoteIfOwned ? "Fallback Emote" : "Reply Emote";
            var replyCmd = configuration.ReplyFallbackEmoteCommand;

            if (DrawEmotePicker(pickerLabel, "reply_emote", ref replyCmd, ref replyEmoteSearch))
            {
                configuration.ReplyFallbackEmoteCommand = replyCmd;
                changed = true;
            }

            ImGui.SetNextItemWidth(280);
            if (ImGui.InputText("Reply Emote Command", ref replyCmd, 128))
            {
                configuration.ReplyFallbackEmoteCommand = replyCmd;
                changed = true;
            }

            if (EmoteExecutor.NormalizeEmoteCommand(configuration.ReplyFallbackEmoteCommand, motionOnly: false) is null)
            {
                ImGui.TextColored(ColorRed, "Enter a valid slash command starting with '/' (e.g. /wave).");
            }

            if (ImGui.Button("Test Reply Emote on Current Target"))
            {
                var testMotion = configuration.ReplyMotionMode == ReplyMotionMode.AlwaysMotion;
                RunManualTest(configuration.ReplyFallbackEmoteCommand, testMotion);
            }
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        ImGui.TextUnformatted("Reply Behavior & Cooldowns");
        ImGui.Spacing();

        ImGui.SetNextItemWidth(220);
        var currentMotionModeLabel = Configuration.GetReplyMotionModeDisplayName(configuration.ReplyMotionMode);
        if (ImGui.BeginCombo("Reply Motion Mode", currentMotionModeLabel))
        {
            foreach (var mode in AllReplyMotionModes)
            {
                var isSelected = mode == configuration.ReplyMotionMode;
                if (ImGui.Selectable(Configuration.GetReplyMotionModeDisplayName(mode), isSelected))
                {
                    configuration.ReplyMotionMode = mode;
                    changed = true;
                }

                if (isSelected)
                {
                    ImGui.SetItemDefaultFocus();
                }
            }

            ImGui.EndCombo();
        }

        var replyRandomize = configuration.ReplyRandomizeDelay;
        var replyMin = configuration.ReplyDelayMinSeconds;
        var replyMax = configuration.ReplyDelayMaxSeconds;
        DrawDelayControls("reply", ref replyRandomize, ref replyMin, ref replyMax, 10.0f, ref changed);
        configuration.ReplyRandomizeDelay = replyRandomize;
        configuration.ReplyDelayMinSeconds = replyMin;
        configuration.ReplyDelayMaxSeconds = replyMax;

        ImGui.Spacing();
        var maxDistanceFeet = configuration.ReplyMaxDistanceFeet;
        ImGui.SetNextItemWidth(200);
        if (ImGui.SliderFloat("Max Reply Range (ft)", ref maxDistanceFeet, 5.0f, 100.0f, "%.1f ft"))
        {
            configuration.ReplyMaxDistanceFeet = maxDistanceFeet;
            changed = true;
        }

        ImGui.SameLine();
        ImGui.TextColored(ColorMuted, $"({maxDistanceFeet / 3.0f:F2} yalms)");

        var replyGlobalCooldown = configuration.ReplyGlobalCooldownSeconds;
        ImGui.SetNextItemWidth(200);
        if (ImGui.DragFloat("Global Reply Cooldown (s)", ref replyGlobalCooldown, 0.5f, 1.0f, 60.0f, "%.1f s"))
        {
            configuration.ReplyGlobalCooldownSeconds = Math.Clamp(replyGlobalCooldown, 1.0f, 60.0f);
            changed = true;
        }

        var replyPerPlayerCooldown = configuration.ReplyPerPlayerCooldownSeconds;
        ImGui.SetNextItemWidth(200);
        if (ImGui.DragFloat("Per-Player Reply Cooldown (s)", ref replyPerPlayerCooldown, 1.0f, 3.0f, 3600.0f, "%.0f s"))
        {
            configuration.ReplyPerPlayerCooldownSeconds = Math.Clamp(replyPerPlayerCooldown, 3.0f, 3600.0f);
            changed = true;
        }

        var applyFilter = configuration.ReplyApplyRaceGenderFilter;
        if (ImGui.Checkbox("Only reply to matching Target Race & Gender", ref applyFilter))
        {
            configuration.ReplyApplyRaceGenderFilter = applyFilter;
            changed = true;
        }

        var ignoreMotion = configuration.ReplyIgnoreMotionOnly;
        if (ImGui.Checkbox("Ignore incoming motion-only emotes", ref ignoreMotion))
        {
            configuration.ReplyIgnoreMotionOnly = ignoreMotion;
            changed = true;
        }
    }

    private void DrawSharedFooter(ref bool changed)
    {
        ImGui.TextUnformatted("Shared Settings");
        ImGui.Spacing();

        var skipWhileMounted = configuration.SkipWhileMounted;
        if (ImGui.Checkbox("Skip while mounted", ref skipWhileMounted))
        {
            configuration.SkipWhileMounted = skipWhileMounted;
            changed = true;
        }

        var restoreTarget = configuration.RestorePreviousTarget;
        if (ImGui.Checkbox("Restore previous target after emoting", ref restoreTarget))
        {
            configuration.RestorePreviousTarget = restoreTarget;
            changed = true;
        }

        ImGui.Spacing();
        if (ImGui.Button("Reset All Cooldowns"))
        {
            reactionEngine.ResetCooldowns();
            testFeedback = "All cooldowns cleared.";
            testFeedbackIsError = false;
        }

        if (!string.IsNullOrEmpty(testFeedback))
        {
            ImGui.SameLine();
            ImGui.TextColored(testFeedbackIsError ? ColorRed : ColorGreen, testFeedback);
        }
    }

    private static void DrawDelayControls(
        string idSuffix,
        ref bool randomize,
        ref float minSeconds,
        ref float maxSeconds,
        float sliderMax,
        ref bool changed)
    {
        if (ImGui.Checkbox($"Randomize delay###rand_{idSuffix}", ref randomize))
        {
            changed = true;
        }

        if (randomize)
        {
            ImGui.SetNextItemWidth(200);
            if (ImGui.SliderFloat($"Min Delay (s)###min_{idSuffix}", ref minSeconds, 0.0f, sliderMax, "%.2f s"))
            {
                if (maxSeconds < minSeconds)
                    maxSeconds = minSeconds;
                changed = true;
            }

            ImGui.SetNextItemWidth(200);
            if (ImGui.SliderFloat($"Max Delay (s)###max_{idSuffix}", ref maxSeconds, 0.0f, sliderMax, "%.2f s"))
            {
                if (minSeconds > maxSeconds)
                    minSeconds = maxSeconds;
                changed = true;
            }
        }
        else
        {
            ImGui.SetNextItemWidth(200);
            if (ImGui.SliderFloat($"Delay (s)###fixed_{idSuffix}", ref minSeconds, 0.0f, sliderMax, "%.2f s"))
            {
                if (maxSeconds < minSeconds)
                    maxSeconds = minSeconds;
                changed = true;
            }
        }
    }

    private void DrawStatusBadge(string status)
    {
        var statusColor = status switch
        {
            "Active" => ColorGreen,
            "Disabled" => ColorRed,
            "Hook Failed" => ColorRed,
            _ when status.StartsWith("Paused", StringComparison.Ordinal) => ColorYellow,
            _ => ColorMuted,
        };
        ImGui.TextColored(statusColor, $"[{status}]");
    }

    private bool DrawEmotePicker(string label, string idSuffix, ref string selectedCommand, ref string searchFilter)
    {
        var emotes = emoteExecutor.AvailableEmotes;
        var currentPreview = GetEmotePreview(emotes, selectedCommand);
        var updated = false;

        ImGui.SetNextItemWidth(280);
        if (ImGui.BeginCombo($"{label}###combo_{idSuffix}", currentPreview))
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint($"##search_{idSuffix}", "Search emotes...", ref searchFilter, 64);
            ImGui.Separator();

            var filter = searchFilter.Trim();
            foreach (var emote in emotes)
            {
                if (!string.IsNullOrEmpty(filter)
                    && !emote.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    && !emote.Command.Contains(filter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var itemLabel = $"{emote.Name} ({emote.Command})###{idSuffix}_{emote.RowId}";
                var isSelected = string.Equals(emote.Command, selectedCommand, StringComparison.OrdinalIgnoreCase);

                if (ImGui.Selectable(itemLabel, isSelected))
                {
                    selectedCommand = emote.Command;
                    updated = true;
                }

                if (isSelected)
                {
                    ImGui.SetItemDefaultFocus();
                }
            }

            ImGui.EndCombo();
        }

        return updated;
    }

    private void RunManualTest(string rawCommand, bool motionOnly)
    {
        var normalized = EmoteExecutor.NormalizeEmoteCommand(rawCommand, motionOnly);
        if (reactionEngine.IsPlayerBlockedForManualTest(out var blockedReason))
        {
            testFeedback = blockedReason;
            testFeedbackIsError = true;
        }
        else if (normalized is null)
        {
            testFeedback = "Invalid emote command.";
            testFeedbackIsError = true;
        }
        else if (emoteExecutor.ExecuteEmoteCommand(rawCommand, motionOnly))
        {
            testFeedback = $"Executed '{normalized}'.";
            testFeedbackIsError = false;
        }
        else
        {
            testFeedback = "Failed to execute emote command.";
            testFeedbackIsError = true;
        }
    }

    private static string GetEmotePreview(IReadOnlyList<EmoteEntry> emotes, string command)
    {
        foreach (var emote in emotes)
        {
            if (string.Equals(emote.Command, command, StringComparison.OrdinalIgnoreCase))
            {
                return $"{emote.Name} ({emote.Command})";
            }
        }

        return string.IsNullOrWhiteSpace(command)
            ? "Choose an emote..."
            : $"Custom ({command})";
    }
}
