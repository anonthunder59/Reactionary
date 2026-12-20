using System.Text;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace Reactionary.Services;

public readonly record struct EmoteEntry(uint RowId, string Name, string Command);

public sealed class EmoteExecutor
{
    private const int MaxCommandBytes = 200;

    private readonly IUnlockState unlockState;
    private readonly IPluginLog log;
    private readonly List<EmoteEntry> availableEmotes = [];
    private readonly Dictionary<uint, EmoteEntry> emotesById = [];
    private readonly Dictionary<uint, EmoteEntry> emotesByLogMessageTargeted = [];
    private readonly Dictionary<string, EmoteEntry> emotesByName = new(StringComparer.OrdinalIgnoreCase);
    private ExcelSheet<Emote>? emoteSheet;

    public IReadOnlyList<EmoteEntry> AvailableEmotes => availableEmotes;

    public EmoteExecutor(IDataManager dataManager, IUnlockState unlockState, IPluginLog log)
    {
        this.unlockState = unlockState;
        this.log = log;
        LoadEmoteCatalog(dataManager);
    }

    private void LoadEmoteCatalog(IDataManager dataManager)
    {
        try
        {
            var sheet = dataManager.GetExcelSheet<Emote>();
            emoteSheet = sheet;
            var seenCommands = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var row in sheet)
            {
                if (row.RowId == 0)
                    continue;

                var name = row.Name.ExtractText().Trim();
                if (string.IsNullOrEmpty(name))
                    continue;

                var textCommand = row.TextCommand;
                if (!textCommand.IsValid)
                    continue;

                var command = textCommand.Value.Command.ExtractText().Trim();
                if (string.IsNullOrEmpty(command) || !command.StartsWith('/'))
                    continue;

                var entry = new EmoteEntry(row.RowId, name, command);
                emotesById.TryAdd(row.RowId, entry);

                var logMsgTargetedId = row.LogMessageTargeted.RowId;
                if (logMsgTargetedId != 0)
                {
                    emotesByLogMessageTargeted.TryAdd(logMsgTargetedId, entry);
                }

                emotesByName.TryAdd(name, entry);

                if (seenCommands.Add(command))
                {
                    availableEmotes.Add(entry);
                }
            }

            availableEmotes.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            log.Debug($"Loaded {availableEmotes.Count} emotes ({emotesById.Count} playable rows) from game data.");
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to load emote catalog from game data.");
        }
    }

    public bool TryResolvePlayableEmote(uint rawEmoteId, out EmoteEntry entry, out Emote emoteRow)
    {
        entry = default;
        emoteRow = default;

        if (emoteSheet is null || rawEmoteId == 0)
            return false;

        if (emotesById.TryGetValue(rawEmoteId, out entry) && emoteSheet.TryGetRow(entry.RowId, out emoteRow))
            return true;

        if (emoteSheet.TryGetRow(rawEmoteId, out var rawRow))
        {
            var logMsgTargetedId = rawRow.LogMessageTargeted.RowId;
            if (logMsgTargetedId != 0
                && emotesByLogMessageTargeted.TryGetValue(logMsgTargetedId, out entry)
                && emoteSheet.TryGetRow(entry.RowId, out emoteRow))
            {
                return true;
            }

            var rawName = rawRow.Name.ExtractText().Trim();
            if (!string.IsNullOrEmpty(rawName)
                && emotesByName.TryGetValue(rawName, out entry)
                && emoteSheet.TryGetRow(entry.RowId, out emoteRow))
            {
                return true;
            }
        }

        entry = default;
        emoteRow = default;
        return false;
    }

    public bool IsEmoteOwned(Emote emoteRow)
    {
        try
        {
            return unlockState.IsEmoteUnlocked(emoteRow);
        }
        catch (Exception ex)
        {
            log.Error(ex, $"Failed to check unlock state for emote row {emoteRow.RowId}.");
            return false;
        }
    }

    public static string? NormalizeEmoteCommand(string rawCommand, bool motionOnly)
    {
        if (string.IsNullOrWhiteSpace(rawCommand))
            return null;

        var cleaned = rawCommand
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", string.Empty, StringComparison.Ordinal)
            .Replace("\0", string.Empty, StringComparison.Ordinal)
            .Trim();

        if (cleaned.Length <= 1 || !cleaned.StartsWith('/'))
            return null;

        if (motionOnly && !cleaned.EndsWith(" motion", StringComparison.OrdinalIgnoreCase))
        {
            cleaned += " motion";
        }

        if (Encoding.UTF8.GetByteCount(cleaned) > MaxCommandBytes)
            return null;

        return cleaned;
    }

    public unsafe bool ExecuteEmoteCommand(string rawCommand, bool motionOnly)
    {
        var command = NormalizeEmoteCommand(rawCommand, motionOnly);
        if (command is null)
        {
            log.Warning($"Ignoring invalid emote command: '{rawCommand}'");
            return false;
        }

        try
        {
            var uiModule = UIModule.Instance();
            if (uiModule is null)
            {
                log.Warning("UIModule.Instance() returned null; cannot execute emote.");
                return false;
            }

            Utf8String* utf8String = null;
            try
            {
                utf8String = Utf8String.FromString(command);
                if (utf8String is null)
                {
                    log.Warning("Utf8String.FromString returned null.");
                    return false;
                }

                utf8String->SanitizeString((AllowedEntities)0x27F);
                uiModule->ProcessChatBoxEntry(utf8String);
                return true;
            }
            finally
            {
                if (utf8String is not null)
                {
                    utf8String->Dtor(true);
                }
            }
        }
        catch (Exception ex)
        {
            log.Error(ex, $"Failed to execute emote command '{command}'.");
            return false;
        }
    }
}
