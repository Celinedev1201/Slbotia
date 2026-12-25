using SLBot.Util;
using LibreMetaverse;
using LibreMetaverse.RLV;

namespace SLBot.Sl;

/// Lecture de l'inventaire pour les requêtes RLV (@getinv, @getinvworn…) : le dossier #RLV et ce qui y est.
/// Désactivée si le profil est celui d'un mineur (même règle que les commandes d'inventaire).
internal sealed class RlvLecture : RlvCallbacksDefault
{
    private const int ProfondeurMax = 4;
    private readonly GridClient _client;
    private readonly bool _autorise;

    public RlvLecture(GridClient client, bool autorise)
    {
        _client = client;
        _autorise = autorise;
    }

    public override async Task<(bool, InventoryMap?)> TryGetInventoryMapAsync(CancellationToken cancellationToken)
    {
        if (!_autorise) return (false, null!);
        try
        {
            if (await Inventaire.ResoudreAsync(_client, "#RLV", cancellationToken) is not InventoryFolder rlv)
                return (false, null!);

            // Objets attachés, et vêtements portés (couches comprises : alpha, peau, haut…).
            var portes = _client.Appearance.GetAttachments().Select(p => p.UUID).ToHashSet();
            var vetements = new Dictionary<UUID, RlvWearableType>();
            foreach (var w in _client.Appearance.GetWearables())
            {
                if (Enum.TryParse<RlvWearableType>(w.WearableType.ToString(), out var type))
                    vetements[w.ItemID] = type;
            }
            var racine = new RlvSharedFolder(Vers(rlv.UUID), "#RLV");
            await RemplirAsync(racine, rlv.UUID, portes, vetements, 0, cancellationToken);
            return (true, new InventoryMap(racine, Array.Empty<RlvInventoryItem>()));
        }
        catch (Exception ex)
        {
            Log.Error("Lecture du dossier #RLV impossible", ex);
            return (false, null!);
        }
    }

    private async Task RemplirAsync(RlvSharedFolder dossier, UUID id, HashSet<UUID> portes,
        Dictionary<UUID, RlvWearableType> vetements, int profondeur, CancellationToken ct)
    {
        if (profondeur >= ProfondeurMax) return;
        var contenu = await Inventaire.ListerDossierAsync(_client, id, ct);
        foreach (var x in contenu)
        {
            if (x is InventoryFolder f)
            {
                var enfant = dossier.AddChild(Vers(f.UUID), f.Name);
                await RemplirAsync(enfant, f.UUID, portes, vetements, profondeur + 1, ct);
            }
            else if (x is InventoryItem it)
            {
                // Point de fixation non connu ici : un objet porté est marqué « Default ».
                RlvAttachmentPoint? attache = portes.Contains(it.UUID) ? RlvAttachmentPoint.Default : null;
                RlvWearableType? porteComme = vetements.TryGetValue(it.UUID, out var t) ? t : null;
                dossier.AddItem(Vers(it.UUID), it.Name, false, attache, null, porteComme, null);
            }
        }
    }

    internal static Guid Vers(UUID u) => new Guid(u.ToString());
}
