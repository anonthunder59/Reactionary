using System.Text;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using Lumina.Excel.Sheets;

namespace Reactionary.Services;

public readonly record struct EmoteEntry(uint RowId, string Name, string Command);

public sealed class EmoteExecutor
{
    private const int MaxCommandBytes = 200;

    private readonly IPluginLog log;
    private readonly List<EmoteEntry> availableEmotes = [];

    public IReadOnlyList<EmoteEntry> AvailableEmotes => availableEmotes;

    public EmoteExecutor(IDataManager dataManager, IPluginLog log)
    {
        this.log = log;
        LoadEmoteCatalog(dataManager);
    }

    private void LoadEmoteCatalog(IDataManager dataManager)
    {
        try
        {
            var sheet = dataManager.GetExcelSheet<Emote>();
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

                if (seenCommands.Add(command))
                {
                    availableEmotes.Add(new EmoteEntry(row.RowId, name, command));
                }
            }

            availableEmotes.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            log.Debug($"Loaded {availableEmotes.Count} emotes from game data.");
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to load emote catalog from game data.");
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
