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

    public bool SkipWhileMounted { get; set; } = true;

    public bool RestorePreviousTarget { get; set; } = false;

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
}
