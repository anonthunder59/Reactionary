using System.Text;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace Reactionary.Services;

public readonly record struct EmoteEntry(uint RowId, string Name, string Command, string Label);

public sealed class EmoteExecutor
{
    private const int MaxCommandBytes = 200;

    private readonly IUnlockState unlockState;
    private readonly IPluginLog log;
    private readonly ExcelSheet<Emote>? emoteSheet;
    private readonly EmoteEntry[] playableRows;
    private readonly int[] idToPlayable;
    private readonly Dictionary<uint, int> logMsgToPlayable = [];
    private readonly Dictionary<string, int> nameToPlayable = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> cmdToLabel = new(StringComparer.OrdinalIgnoreCase);

    public EmoteEntry[] AvailableEmotes { get; }

    public EmoteExecutor(IDataManager dataManager, IUnlockState unlockState, IPluginLog log)
    {
        this.unlockState = unlockState;
        this.log = log;

        var playable = new List<EmoteEntry>(256);
        var unique = new List<EmoteEntry>(256);
        uint maxId = 0;

        try
        {
            emoteSheet = dataManager.GetExcelSheet<Emote>();
            foreach (var row in emoteSheet)
            {
                if (row.RowId == 0 || !row.TextCommand.IsValid) continue;
                var name = row.Name.ExtractText().Trim();
                var cmd = row.TextCommand.Value.Command.ExtractText().Trim();
                if (name.Length == 0 || cmd.Length <= 1 || cmd[0] != '/') continue;

                var idx = playable.Count;
                var entry = new EmoteEntry(row.RowId, name, cmd, $"{name} ({cmd})");
                playable.Add(entry);
                if (row.RowId > maxId) maxId = row.RowId;
                if (row.LogMessageTargeted.RowId != 0) logMsgToPlayable.TryAdd(row.LogMessageTargeted.RowId, idx);
                nameToPlayable.TryAdd(name, idx);
                if (cmdToLabel.TryAdd(cmd, entry.Label)) unique.Add(entry);
            }
            unique.Sort(static (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) { log.Error(ex, "Failed to load emote catalog."); }

        playableRows = [.. playable];
        AvailableEmotes = [.. unique];
        idToPlayable = new int[maxId + 1];
        Array.Fill(idToPlayable, -1);
        for (var i = 0; i < playableRows.Length; i++) idToPlayable[playableRows[i].RowId] = i;
    }

    public string GetPreviewLabel(string command)
        => string.IsNullOrWhiteSpace(command) ? "Choose an emote..."
            : cmdToLabel.TryGetValue(command, out var label) ? label : $"Custom ({command})";

    public bool TryResolvePlayableEmote(uint rawEmoteId, out EmoteEntry entry, out Emote emoteRow)
    {
        if (emoteSheet is not null && rawEmoteId != 0)
        {
            var idx = rawEmoteId < (uint)idToPlayable.Length ? idToPlayable[rawEmoteId] : -1;
            if (idx < 0 && emoteSheet.TryGetRow(rawEmoteId, out var raw))
            {
                var logId = raw.LogMessageTargeted.RowId;
                if (logId == 0 || !logMsgToPlayable.TryGetValue(logId, out idx))
                {
                    var name = raw.Name.ExtractText().Trim();
                    if (name.Length == 0 || !nameToPlayable.TryGetValue(name, out idx)) idx = -1;
                }
            }
            if (idx >= 0 && emoteSheet.TryGetRow(playableRows[idx].RowId, out emoteRow))
            {
                entry = playableRows[idx];
                return true;
            }
        }
        entry = default;
        emoteRow = default;
        return false;
    }

    public bool IsEmoteOwned(Emote emoteRow)
    {
        try { return unlockState.IsEmoteUnlocked(emoteRow); }
        catch (Exception ex) { log.Error(ex, $"Unlock check failed for emote {emoteRow.RowId}."); return false; }
    }

    public static string? NormalizeEmoteCommand(string rawCommand, bool motionOnly)
    {
        if (string.IsNullOrWhiteSpace(rawCommand)) return null;
        var span = rawCommand.AsSpan().Trim();
        var cmd = span.IndexOfAny('\r', '\n', '\0') >= 0
            ? string.Concat(span.ToString().Split(['\r', '\n', '\0'], StringSplitOptions.RemoveEmptyEntries)).Trim()
            : (span.Length == rawCommand.Length ? rawCommand : span.ToString());

        if (cmd.Length <= 1 || cmd[0] != '/') return null;
        if (motionOnly && !cmd.EndsWith(" motion", StringComparison.OrdinalIgnoreCase)) cmd += " motion";
        return Encoding.UTF8.GetByteCount(cmd) <= MaxCommandBytes ? cmd : null;
    }

    public unsafe bool ExecuteEmoteCommand(string rawCommand, bool motionOnly)
    {
        var command = NormalizeEmoteCommand(rawCommand, motionOnly);
        if (command is null) return false;
        try
        {
            var ui = UIModule.Instance();
            if (ui is null) return false;
            var utf8 = Utf8String.FromString(command);
            if (utf8 is null) return false;
            try { utf8->SanitizeString((AllowedEntities)0x27F); ui->ProcessChatBoxEntry(utf8); return true; }
            finally { utf8->Dtor(true); }
        }
        catch (Exception ex) { log.Error(ex, $"Failed to execute '{command}'."); return false; }
    }
}
