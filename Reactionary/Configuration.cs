using Dalamud.Configuration;
using Dalamud.Plugin;
using Newtonsoft.Json;

namespace Reactionary;

public enum TargetRace : byte { Any, Hyur, Elezen, Lalafell, Miqote, Roegadyn, AuRa, Hrothgar, Viera }
public enum TargetGender { Any = -1, Male = 0, Female = 1 }
public enum ReplyFallbackBehavior { UseFallbackEmote, DoNotReply }
public enum ReplyMotionMode { MatchSender, AlwaysMotion, NeverMotion }

[Serializable]
public class Configuration : IPluginConfiguration
{
    public static readonly string[] RaceNames = ["Any Race", "Hyur", "Elezen", "Lalafell", "Miqo'te", "Roegadyn", "Au Ra", "Hrothgar", "Viera"];
    public static readonly string[] GenderNames = ["Any Gender", "Male", "Female"];
    public static readonly string[] FallbackNames = ["Use Fallback Emote", "Do Not Reply"];
    public static readonly string[] MotionModeNames = ["Match Sender", "Always Motion", "Never Motion"];

    public int Version { get; set; }
    public bool Enabled = true;
    public TargetRace TargetRace = TargetRace.Lalafell;
    public TargetGender TargetGender = TargetGender.Any;
    public string EmoteCommand = "/pet";
    public bool MotionOnly;
    public float RangeFeet = 15f;
    public float GlobalCooldownSeconds = 5f;
    public float PerPlayerCooldownSeconds = 60f;
    public bool RequireLeaveRange = true;
    public bool ProximityRandomizeDelay = true;
    public float ProximityDelayMinSeconds = 0.5f;
    public float ProximityDelayMaxSeconds = 2f;
    public bool SkipWhileMounted = true;
    public bool RestorePreviousTarget;

    public bool ReplyEnabled = true;
    public bool ReplyWithSameEmoteIfOwned = true;
    public ReplyFallbackBehavior ReplyUnownedBehavior = ReplyFallbackBehavior.UseFallbackEmote;
    public string ReplyFallbackEmoteCommand = "/wave";
    public ReplyMotionMode ReplyMotionMode = ReplyMotionMode.MatchSender;
    public bool ReplyRandomizeDelay = true;
    public float ReplyDelayMinSeconds = 0.8f;
    public float ReplyDelayMaxSeconds = 2.5f;
    public float ReplyMaxDistanceFeet = 30f;
    public float ReplyGlobalCooldownSeconds = 3f;
    public float ReplyPerPlayerCooldownSeconds = 30f;
    public bool ReplyApplyRaceGenderFilter;
    public bool ReplyIgnoreMotionOnly;

    [JsonIgnore] public float RangeYalms => RangeFeet / 3f;
    [JsonIgnore] public float ReplyMaxDistanceYalms => ReplyMaxDistanceFeet / 3f;
    [JsonIgnore] private IDalamudPluginInterface? pluginInterface;

    public void Initialize(IDalamudPluginInterface pi) => pluginInterface = pi;
    public void Save() => pluginInterface?.SavePluginConfig(this);
}
