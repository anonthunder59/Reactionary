using System.Collections.Concurrent;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace Reactionary.Services;

public readonly record struct IncomingEmoteEvent(
    uint SenderEntityId,
    uint EmoteId,
    bool WasMotionOnly,
    DateTime ReceivedUtc);

public sealed unsafe class EmoteListener : IDisposable
{
    private const int MaxQueueSize = 32;
    private const ulong InvalidGameObjectId = 0xE0000000UL;

    private readonly IObjectTable objectTable;
    private readonly IPluginLog log;
    private readonly ConcurrentQueue<IncomingEmoteEvent> queue = new();
    private Hook<EmoteController.Delegates.PlayEmote>? playEmoteHook;

    public bool IsHookActive { get; private set; }

    public EmoteListener(
        IGameInteropProvider gameInteropProvider,
        IObjectTable objectTable,
        IPluginLog log)
    {
        this.objectTable = objectTable;
        this.log = log;

        try
        {
            var address = EmoteController.Addresses.PlayEmote.Value;
            if (address == 0)
            {
                log.Error("EmoteController.Addresses.PlayEmote resolved to 0; emote reply hook disabled.");
                return;
            }

            playEmoteHook = gameInteropProvider.HookFromAddress<EmoteController.Delegates.PlayEmote>(
                address,
                OnPlayEmoteDetour);
            playEmoteHook.Enable();
            IsHookActive = true;
            log.Debug("EmoteController.PlayEmote hook enabled for emote replies.");
        }
        catch (Exception ex)
        {
            IsHookActive = false;
            log.Error(ex, "Failed to hook EmoteController.PlayEmote; emote replies will be unavailable.");
        }
    }

    public bool TryDequeue(out IncomingEmoteEvent incoming)
    {
        return queue.TryDequeue(out incoming);
    }

    private bool OnPlayEmoteDetour(
        EmoteController* thisPtr,
        uint emoteId,
        EmoteController.PlayEmoteOption* options)
    {
        var result = playEmoteHook!.Original(thisPtr, emoteId, options);

        try
        {
            if (thisPtr is null || thisPtr->OwnerObject is null || emoteId == 0)
                return result;

            var owner = thisPtr->OwnerObject;
            if (owner->ObjectKind != ObjectKind.Pc)
                return result;

            var localPlayer = objectTable.LocalPlayer;
            if (localPlayer is null || owner->EntityId == 0 || owner->EntityId == localPlayer.EntityId)
                return result;

            var targetId = options is not null ? (ulong)options->TargetId : (ulong)thisPtr->Target;
            if (targetId == 0 || targetId == InvalidGameObjectId || targetId != localPlayer.GameObjectId)
                return result;

            var wasMotionOnly = options is not null && options->DisableLogMessage;

            while (queue.Count >= MaxQueueSize && queue.TryDequeue(out _))
            {
            }

            queue.Enqueue(new IncomingEmoteEvent(owner->EntityId, emoteId, wasMotionOnly, DateTime.UtcNow));
        }
        catch (Exception ex)
        {
            log.Error(ex, "Error in EmoteController.PlayEmote detour.");
        }

        return result;
    }

    public void Dispose()
    {
        IsHookActive = false;
        playEmoteHook?.Dispose();
        playEmoteHook = null;
        while (queue.TryDequeue(out _))
        {
        }
    }
}
