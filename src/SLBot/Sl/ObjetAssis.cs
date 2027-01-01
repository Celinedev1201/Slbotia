using LibreMetaverse;
using SLBot.Ai;
using SLBot.Util;

namespace SLBot.Sl;

/// <summary>
/// Ce que le bot sait de son corps : le nom de l'objet sur lequel il est assis, et les objets et vêtements qu'il porte.
/// Le nom de l'objet assis est demandé au simulateur (SelectObject → événement ObjectProperties) si le bot ne l'a pas.
/// Le repérage du nom se fait ensuite sans IA (ReperageObjets).
///
/// API vérifiée dans la doc XML de LibreMetaverse 3.5.1 : Client.Objects.SelectObject(simulateur, localId),
/// événement Client.Objects.ObjectProperties (e.Properties.ObjectID, e.Properties.Name),
/// Client.Appearance.GetAttachments(), Client.Appearance.GetWearables() (ItemID), Client.Inventory.Store.Contains(uuid).
/// Non compilé ni testé en jeu.
/// </summary>
public static class ObjetAssis
{
    private static readonly TimeSpan Delai = TimeSpan.FromSeconds(5);
    private static readonly Dictionary<UUID, string> NomsConnus = new();
    private static readonly object Sync = new();

    /// <summary>Lignes de contexte (assis, portés). Vide en cas d'erreur : on n'empêche pas la réponse.</summary>
    public static async Task<List<string>> LignesCorpsAsync(SlSession session, CancellationToken ct)
    {
        try
        {
            var assis = session.Client.Self.SittingOn != 0;
            var nom = assis ? await NomAssisAsync(session, ct) : null;
            return ReperageObjets.Lignes(assis, nom, NomsPortes(session));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warn($"Repérage du corps impossible : {ex.GetType().Name} — {ex.Message}");
            return new List<string>();
        }
    }

    /// <summary>Nom de l'objet sur lequel le bot est assis, ou null si inconnu.</summary>
    public static async Task<string?> NomAssisAsync(SlSession session, CancellationToken ct)
    {
        var client = session.Client;
        var local = client.Self.SittingOn;
        if (local == 0) return null;
        var sim = client.Network.CurrentSim;
        if (sim is null || !sim.ObjectsPrimitives.TryGetValue(local, out var objet)) return null;

        lock (Sync)
        {
            if (NomsConnus.TryGetValue(objet.ID, out var connu)) return connu;
        }

        var nom = objet.Properties?.Name;
        if (string.IsNullOrWhiteSpace(nom))
        {
            var recu = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnProprietes(object? s, ObjectPropertiesEventArgs e)
            {
                if (e.Properties.ObjectID == objet.ID) recu.TrySetResult(e.Properties.Name);
            }
            client.Objects.ObjectProperties += OnProprietes;
            try
            {
                client.Objects.SelectObject(sim, local);
                var fini = await Task.WhenAny(recu.Task, Task.Delay(Delai, ct));
                nom = fini == recu.Task ? recu.Task.Result : null;
            }
            finally
            {
                client.Objects.ObjectProperties -= OnProprietes;
            }
        }

        if (string.IsNullOrWhiteSpace(nom)) return null;
        lock (Sync) NomsConnus[objet.ID] = nom;
        return nom;
    }

    /// <summary>Noms des objets portés et des vêtements portés (tels qu'ils sont dans l'inventaire).</summary>
    public static List<string> NomsPortes(SlSession session)
    {
        var client = session.Client;
        var noms = new List<string>();
        foreach (var objet in client.Appearance.GetAttachments())
        {
            if (!string.IsNullOrWhiteSpace(objet.Name)) noms.Add(objet.Name);
        }
        foreach (var w in client.Appearance.GetWearables())
        {
            if (w.ItemID == UUID.Zero || !client.Inventory.Store.Contains(w.ItemID)) continue;
            if (client.Inventory.Store[w.ItemID] is InventoryItem vetement && !string.IsNullOrWhiteSpace(vetement.Name))
                noms.Add(vetement.Name);
        }
        return noms.Distinct().ToList();
    }
}
