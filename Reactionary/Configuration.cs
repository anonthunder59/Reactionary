using Dalamud.Configuration;
using Dalamud.Plugin;
using Newtonsoft.Json;

namespace Reactionary;

public enum TargetRace : byte
{
    Any = 0,
    Hyur = 1,
    Elezen = 2,
    Lalafell = 3,
    Miqote = 4,
    Roegadyn = 5,
    AuRa = 6,
    Hrothgar = 7,
    Viera = 8,
}

public enum TargetGender : int
{
    Any = -1,
    Male = 0,
    Female = 1,
}

public enum ReplyFallbackBehavior
{
    UseFallbackEmote = 0,
    DoNotReply = 1,
}

public enum ReplyMotionMode
{
    MatchSender = 0,
    AlwaysMotion = 1,
    NeverMotion = 2,
}

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 0;

    public bool Enabled { get; set; } = true;

    public TargetRace TargetRace { get; set; } = TargetRace.Lalafell;

    public TargetGender TargetGender { get; set; } = TargetGender.Any;

    public string EmoteCommand { get; set; } = "/pet";

    public bool MotionOnly { get; set; } = false;

    public float RangeFeet { get; set; } = 15.0f;

    [JsonIgnore]
    public float RangeYalms => RangeFeet / 3.0f;

    public float GlobalCooldownSeconds { get; set; } = 5.0f;

    public float PerPlayerCooldownSeconds { get; set; } = 60.0f;

    public bool RequireLeaveRange { get; set; } = true;

    public bool ProximityRandomizeDelay { get; set; } = true;

    public float ProximityDelayMinSeconds { get; set; } = 0.5f;

    public float ProximityDelayMaxSeconds { get; set; } = 2.0f;

    public bool SkipWhileMounted { get; set; } = true;

    public bool RestorePreviousTarget { get; set; } = false;

    public bool ReplyEnabled { get; set; } = true;

    public bool ReplyWithSameEmoteIfOwned { get; set; } = true;

    public ReplyFallbackBehavior ReplyUnownedBehavior { get; set; } = ReplyFallbackBehavior.UseFallbackEmote;

    public string ReplyFallbackEmoteCommand { get; set; } = "/wave";

    public ReplyMotionMode ReplyMotionMode { get; set; } = ReplyMotionMode.MatchSender;

    public bool ReplyRandomizeDelay { get; set; } = true;

    public float ReplyDelayMinSeconds { get; set; } = 0.8f;

    public float ReplyDelayMaxSeconds { get; set; } = 2.5f;

    public float ReplyMaxDistanceFeet { get; set; } = 30.0f;

    [JsonIgnore]
    public float ReplyMaxDistanceYalms => ReplyMaxDistanceFeet / 3.0f;

    public float ReplyGlobalCooldownSeconds { get; set; } = 3.0f;

    public float ReplyPerPlayerCooldownSeconds { get; set; } = 30.0f;

    public bool ReplyApplyRaceGenderFilter { get; set; } = false;

    public bool ReplyIgnoreMotionOnly { get; set; } = false;

    [JsonIgnore]
    private IDalamudPluginInterface? pluginInterface;

    public void Initialize(IDalamudPluginInterface pluginInterface)
    {
        this.pluginInterface = pluginInterface;
    }

    public void Save()
    {
        pluginInterface?.SavePluginConfig(this);
    }

    public static string GetRaceDisplayName(TargetRace race) => race switch
    {
        TargetRace.Any => "Any Race",
        TargetRace.Hyur => "Hyur",
        TargetRace.Elezen => "Elezen",
        TargetRace.Lalafell => "Lalafell",
        TargetRace.Miqote => "Miqo'te",
        TargetRace.Roegadyn => "Roegadyn",
        TargetRace.AuRa => "Au Ra",
        TargetRace.Hrothgar => "Hrothgar",
        TargetRace.Viera => "Viera",
        _ => race.ToString(),
    };

    public static string GetGenderDisplayName(TargetGender gender) => gender switch
    {
        TargetGender.Any => "Any Gender",
        TargetGender.Male => "Male",
        TargetGender.Female => "Female",
        _ => gender.ToString(),
    };

    public static string GetReplyFallbackDisplayName(ReplyFallbackBehavior behavior) => behavior switch
    {
        ReplyFallbackBehavior.UseFallbackEmote => "Use Fallback Emote",
        ReplyFallbackBehavior.DoNotReply => "Do Not Reply",
        _ => behavior.ToString(),
    };

    public static string GetReplyMotionModeDisplayName(ReplyMotionMode mode) => mode switch
    {
        ReplyMotionMode.MatchSender => "Match Sender",
        ReplyMotionMode.AlwaysMotion => "Always Motion",
        ReplyMotionMode.NeverMotion => "Never Motion",
        _ => mode.ToString(),
    };
}
