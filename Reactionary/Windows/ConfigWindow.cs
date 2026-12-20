using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Reactionary.Services;

namespace Reactionary.Windows;

public sealed class ConfigWindow : Window, IDisposable
{
    private static readonly TargetRace[] AllRaces = Enum.GetValues<TargetRace>();
    private static readonly TargetGender[] AllGenders = Enum.GetValues<TargetGender>();

    private static readonly Vector4 ColorGreen = new(0.35f, 0.85f, 0.45f, 1.0f);
    private static readonly Vector4 ColorYellow = new(0.95f, 0.80f, 0.30f, 1.0f);
    private static readonly Vector4 ColorRed = new(0.90f, 0.40f, 0.40f, 1.0f);
    private static readonly Vector4 ColorMuted = new(0.65f, 0.65f, 0.65f, 1.0f);

    private readonly Configuration configuration;
    private readonly EmoteExecutor emoteExecutor;
    private readonly ReactionEngine reactionEngine;

    private string emoteSearchFilter = string.Empty;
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

        Size = new Vector2(460, 520);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(380, 420),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    public void Dispose()
    {
    }

    public override void Draw()
    {
        var changed = false;

        DrawStatusSection(ref changed);
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        DrawTargetFilterSection(ref changed);
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        DrawEmoteSection(ref changed);
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        DrawRangeAndBehaviorSection(ref changed);

        if (changed)
        {
            configuration.Save();
        }
    }

    private void DrawStatusSection(ref bool changed)
    {
        var enabled = configuration.Enabled;
        if (ImGui.Checkbox("Enable Auto-Emote", ref enabled))
        {
            configuration.Enabled = enabled;
            changed = true;
        }

        ImGui.SameLine();
        var status = reactionEngine.StatusText;
        var statusColor = status switch
        {
            "Active" => ColorGreen,
            "Disabled" => ColorRed,
            _ when status.StartsWith("Paused", StringComparison.Ordinal) => ColorYellow,
            _ => ColorMuted,
        };
        ImGui.TextColored(statusColor, $"[{status}]");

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
    }

    private void DrawTargetFilterSection(ref bool changed)
    {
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
    }

    private void DrawEmoteSection(ref bool changed)
    {
        ImGui.TextUnformatted("Emote Settings");
        ImGui.Spacing();

        var emotes = emoteExecutor.AvailableEmotes;
        var currentPreview = GetCurrentEmotePreview(emotes);

        ImGui.SetNextItemWidth(280);
        if (ImGui.BeginCombo("Select Emote", currentPreview))
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##EmoteSearch", "Search emotes...", ref emoteSearchFilter, 64);
            ImGui.Separator();

            var filter = emoteSearchFilter.Trim();
            foreach (var emote in emotes)
            {
                if (!string.IsNullOrEmpty(filter)
                    && !emote.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    && !emote.Command.Contains(filter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var label = $"{emote.Name} ({emote.Command})###emote_{emote.RowId}";
                var isSelected = string.Equals(emote.Command, configuration.EmoteCommand, StringComparison.OrdinalIgnoreCase);

                if (ImGui.Selectable(label, isSelected))
                {
                    configuration.EmoteCommand = emote.Command;
                    changed = true;
                }

                if (isSelected)
                {
                    ImGui.SetItemDefaultFocus();
                }
            }

            ImGui.EndCombo();
        }

        ImGui.SetNextItemWidth(280);
        var command = configuration.EmoteCommand;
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
            else if (emoteExecutor.ExecuteEmoteCommand(configuration.EmoteCommand, configuration.MotionOnly))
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

        if (!string.IsNullOrEmpty(testFeedback))
        {
            ImGui.SameLine();
            ImGui.TextColored(testFeedbackIsError ? ColorRed : ColorGreen, testFeedback);
        }
    }

    private void DrawRangeAndBehaviorSection(ref bool changed)
    {
        ImGui.TextUnformatted("Range & Behavior");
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
        if (ImGui.Button("Reset Cooldowns"))
        {
            reactionEngine.ResetCooldowns();
            testFeedback = "Cooldowns cleared.";
            testFeedbackIsError = false;
        }
    }

    private string GetCurrentEmotePreview(IReadOnlyList<EmoteEntry> emotes)
    {
        foreach (var emote in emotes)
        {
            if (string.Equals(emote.Command, configuration.EmoteCommand, StringComparison.OrdinalIgnoreCase))
            {
                return $"{emote.Name} ({emote.Command})";
            }
        }

        return string.IsNullOrWhiteSpace(configuration.EmoteCommand)
            ? "Choose an emote..."
            : $"Custom ({configuration.EmoteCommand})";
    }
}
