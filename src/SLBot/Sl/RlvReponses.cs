using SLBot.Util;
using LibreMetaverse;
using LibreMetaverse.RLV;

namespace SLBot.Sl;

/// Actions RLV du bot : réponse au canal (@version), et actions d'inventaire (@attach, @detach, @remoutfit).
/// Les autres actions (s'asseoir, téléporter…) ne font rien pour l'instant.
/// Les actions d'inventaire sont désactivées si le profil est celui d'un mineur.
internal sealed class RlvReponses : IRlvActionCallbacks
{
    private readonly GridClient _client;
    private readonly bool _autorise;

    public RlvReponses(GridClient client, bool autorise)
    {
        _client = client;
        _autorise = autorise;
    }

    public Task SendReplyAsync(int channel, string message, CancellationToken cancellationToken)
    {
        _client.Self.Chat(message, channel, ChatType.Normal);
        return Task.CompletedTask;
    }

    public Task AttachAsync(IReadOnlyList<AttachmentRequest> itemsToAttach, CancellationToken cancellationToken)
    {
        if (!_autorise) return Task.CompletedTask;
        foreach (var req in itemsToAttach)
        {
            var objet = Trouver(req.ItemId);
            if (objet is null) continue;
            var point = Enum.TryParse<AttachmentPoint>(req.AttachmentPoint.ToString(), out var p)
                ? p : AttachmentPoint.Default;
            _client.Appearance.Attach(objet, point, req.ReplaceExistingAttachments);
        }
        return Task.CompletedTask;
    }

    public Task DetachAsync(IReadOnlyList<Guid> itemIds, CancellationToken cancellationToken)
    {
        if (!_autorise) return Task.CompletedTask;
        foreach (var id in itemIds)
        {
            var porte = _client.Appearance.GetAttachments().FirstOrDefault(p => p.UUID == Uuid(id));
            if (porte is not null) _client.Appearance.Detach(porte);
        }
        return Task.CompletedTask;
    }

    public Task RemOutfitAsync(IReadOnlyList<Guid> itemIds, CancellationToken cancellationToken)
    {
        if (!_autorise) return Task.CompletedTask;
        var aRetirer = new List<InventoryItem>();
        foreach (var id in itemIds)
        {
            var porte = _client.Appearance.GetAttachments().FirstOrDefault(p => p.UUID == Uuid(id));
            if (porte is not null)
            {
                _client.Appearance.Detach(porte);
                continue;
            }
            var item = Trouver(id);
            if (item is not null) aRetirer.Add(item);
        }
        if (aRetirer.Count > 0) _client.Appearance.RemoveFromOutfit(aRetirer);
        return Task.CompletedTask;
    }

    // Les actions ci-dessous ne sont pas branchées (aucun effet, la commande est acceptée).
    public Task SendInstantMessageAsync(Guid targetUser, string? message, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task SetRotAsync(float angleInRadians, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task AdjustHeightAsync(float distance, float factor, float delta, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task SetCamFOVAsync(float fovInRadians, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task TpToAsync(float x, float y, float z, string? regionName, float? lookat, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task SitAsync(Guid target, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task UnsitAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task SitGroundAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task SetGroupAsync(Guid groupId, string? roleName, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task SetGroupAsync(string groupName, string? roleName, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task SetEnvAsync(string settingName, string? settingValue, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task SetDebugAsync(string settingName, string? settingValue, CancellationToken cancellationToken) => Task.CompletedTask;

    private InventoryItem? Trouver(Guid id)
    {
        try
        {
            return _client.Inventory.Store.GetNodeFor(Uuid(id))?.Data as InventoryItem;
        }
        catch (Exception ex)
        {
            Log.Debug($"Objet RLV introuvable : {ex.Message}");
            return null;
        }
    }

    private static UUID Uuid(Guid g) => new UUID(g.ToString());
}
