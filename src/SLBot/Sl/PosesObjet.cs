using LibreMetaverse;
using SLBot.Util;

namespace SLBot.Sl;

/// <summary>
/// Poses contenues dans l'inventaire de l'objet sur lequel le bot est assis (ex. « pose assise 2 »).
/// !poseobjet liste        : liste les animations de l'objet, numérotées (ordre alphabétique)
/// !poseobjet &lt;n&gt;         : joue l'animation numéro n
/// !poseobjet stop         : arrête la pose
/// Mêmes garde-fous que Posture (sauf personnages enfants et noms interdits).
///
/// API vérifiée dans LibreMetaverse 3.5.1 (réflexion + compilation) :
///   Client.Self.SittingOn                                  → uint (LocalID de l'objet)
///   Client.Network.CurrentSim.ObjectsPrimitives[localId]   → Primitive (ID = UUID de l'objet)
///   Client.Inventory.GetTaskInventoryAsync(uuid, localId, simulateur, ct) → inventaire de l'objet
/// Limite : l'inventaire d'un objet qui n'appartient pas au bot peut être vide ou illisible
/// selon les permissions de l'objet. Non vérifié en jeu.
/// </summary>
public static class PosesObjet
{
    private static readonly TimeSpan Delai = TimeSpan.FromSeconds(20);

    public static async Task<string> CommandeAsync(SlSession session, string arg, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Delai);
        try
        {
            return await ExecuterAsync(session, arg.Trim(), cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return "L'inventaire de l'objet ne répond pas (délai dépassé). Réessaie.";
        }
    }

    /// <summary>
    /// Noms des poses pour le HUD : « [poses]|Nom1|Nom2|... » (8 au maximum, même ordre que « liste »,
    /// donc le numéro d'un bouton du HUD est le numéro envoyé à « !poseobjet ».
    /// Les « | » dans les noms sont remplacés par « / ». Réponse sur un canal, pas d'IM.
    /// </summary>
    public static async Task<string> NomsPourHudAsync(SlSession session, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Delai);
        try
        {
            var client = session.Client;
            var local = client.Self.SittingOn;
            if (local == 0) return "[poses]";
            var sim = client.Network.CurrentSim;
            if (sim is null || !sim.ObjectsPrimitives.TryGetValue(local, out var objet)) return "[poses]";

            var contenu = await client.Inventory.GetTaskInventoryAsync(objet.ID, local, sim, cts.Token);
            var noms = (contenu ?? new List<InventoryBase>())
                .OfType<InventoryItem>()
                .Where(i => i.AssetType == AssetType.Animation)
                .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                .Take(8)
                .Select(p => "|" + p.Name.Replace('|', '/'));
            var texte = "[poses]" + string.Concat(noms);
            return texte.Length > 900 ? texte[..900] : texte;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return "[poses]";
        }
    }

    private static async Task<string> ExecuterAsync(SlSession session, string arg, CancellationToken ct)
    {
        if (arg.Equals("stop", StringComparison.OrdinalIgnoreCase)) return Posture.StopPoses(session);

        var client = session.Client;
        var local = client.Self.SittingOn;
        if (local == 0) return "Je ne suis assis sur aucun objet. Assieds-toi d'abord (!assis <uuid de l'objet>).";

        var sim = client.Network.CurrentSim;
        if (sim is null || !sim.ObjectsPrimitives.TryGetValue(local, out var objet))
            return "L'objet sur lequel je suis assis est introuvable dans la région.";

        var contenu = await client.Inventory.GetTaskInventoryAsync(objet.ID, local, sim, ct);
        var poses = (contenu ?? new List<InventoryBase>())
            .OfType<InventoryItem>()
            .Where(i => i.AssetType == AssetType.Animation)
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (poses.Count == 0)
            return "Cet objet ne contient aucune animation lisible (inventaire vide, ou illisible avec ses permissions).";

        if (arg.Length == 0 || arg.Equals("liste", StringComparison.OrdinalIgnoreCase))
        {
            var morceaux = poses.Select((p, i) => $"{i + 1}. {p.Name}");
            var texte = $"Poses de cet objet ({poses.Count}) : " + string.Join(" | ", morceaux) + ". Joue-en une avec !poseobjet <n>.";
            return texte.Length > 900 ? texte[..900] + " …" : texte;
        }

        if (!int.TryParse(arg, out var n) || n < 1 || n > poses.Count)
            return $"Numéro invalide. Il y a {poses.Count} pose(s) : « !poseobjet liste ».";

        var choisie = poses[n - 1];
        return Posture.StartAnimation(session, choisie.AssetUUID, choisie.Name);
    }
}
