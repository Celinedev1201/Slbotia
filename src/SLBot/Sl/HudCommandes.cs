using LibreMetaverse;
using SLBot.Memory;
using SLBot.Util;

namespace SLBot.Sl;

/// <summary>
/// Lit les commandes HUD écrites par la page de connexion (table commandes_hud) et les exécute pour ce bot :
/// « detache » retire le HUD porté, « attache » le rattache. L'identifiant vient de objets_bot (nom « HUD »).
/// Non vérifié en jeu.
/// </summary>
public static class HudCommandes
{
    private static readonly TimeSpan Intervalle = TimeSpan.FromSeconds(3);

    public static async Task RunAsync(SlSession session, string dossierBot, CancellationToken ct)
    {
        var fichier = BaseBots.Chemin(dossierBot);
        var nom = BaseBots.NomBot(dossierBot);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var db = BaseBots.Ouvrir(fichier);
                var bot = BaseBots.IdBot(db, nom);
                foreach (var (id, action, item) in BaseBots.CommandesHudEnAttente(db, bot))
                {
                    await ExecuterAsync(session, action, item, ct);
                    BaseBots.MarquerCommandeHudFaite(db, id);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                Log.Warn($"HUD : {ex.Message}");
            }

            try
            {
                await Task.Delay(Intervalle, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Trouve l'élément par son chemin (dossier/nom, par exemple AO/MonAO), en lisant les dossiers à la demande.
    /// Une erreur est journalisée puis la commande est tenue pour traitée, pour ne pas la répéter toutes les 3 secondes.
    /// </summary>
    private static async Task ExecuterAsync(SlSession session, string action, string chemin, CancellationToken ct)
    {
        try
        {
            var client = session.Client;
            var element = await Inventaire.ResoudreAsync(client, chemin, ct);
            if (element is not InventoryItem objet)
            {
                Log.Warn($"HUD : élément introuvable dans l'inventaire du bot : « {chemin} ».");
                return;
            }
            switch (action)
            {
                case "detache":
                    client.Appearance.Detach(objet.UUID);
                    await Task.Delay(TimeSpan.FromSeconds(2), ct);
                    Log.Info(client.Appearance.isItemAttached(objet.UUID)
                        ? "HUD : détachement NON confirmé, le HUD est encore porté."
                        : "HUD : détachement confirmé.");
                    break;
                case "attache":
                    client.Appearance.Attach(objet, AttachmentPoint.Default, false);
                    await Task.Delay(TimeSpan.FromSeconds(2), ct);
                    Log.Info(client.Appearance.isItemAttached(objet.UUID)
                        ? $"HUD : rattachement confirmé ({objet.Name})."
                        : $"HUD : rattachement NON confirmé ({objet.Name}).");
                    break;
                default:
                    Log.Warn($"HUD : action inconnue « {action} ».");
                    break;
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Warn($"HUD : {ex.Message}");
        }
    }
}
