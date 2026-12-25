using LibreMetaverse;
using SLBot.Config;
using SLBot.Util;

namespace SLBot.Sl;

/// <summary>
/// Inventaire du bot : lister un dossier, attacher ou détacher un objet ou un dossier de tenue,
/// lancer une animation trouvée dans l'inventaire.
/// Réservé aux bots Bot1 à Bot9 (mêmes garde-fous que Posture : jamais un personnage enfant).
///
/// Chemins : « Dossier/Sous-dossier/Nom », insensible à la casse, relatif à la racine de l'inventaire.
/// Chemin vide = racine.
///
/// API vérifiée dans LibreMetaverse 3.5.1 (XML + compilation) :
///   Client.Inventory.Store.RootFolder                       → InventoryFolder
///   Client.Inventory.RequestFolderContentsAsync(dossier, agent, dossiers, objets, tri, ct) → Task&lt;List&lt;InventoryBase&gt;&gt;
///   Client.Appearance.GetAttachments()                      → objets actuellement portés
///   Client.Appearance.Attach(objet, point, remplacer)       ; Detach(objet)
///   Client.Appearance.AddAttachments(liste, retirerAvant, remplacer)
/// Non vérifié en jeu.
/// </summary>
public static class Inventaire
{
    private static readonly TimeSpan Delai = TimeSpan.FromSeconds(30);
    private const int MaxDossiersRecherche = 80;   // une requête réseau par dossier : on borne
    private const int MaxResultatsRecherche = 25;

    /// <summary>
    /// Tout bot sauf un personnage mineur. Le contrôle propriétaire est fait dans SlSession.
    /// </summary>
    public static bool IsAllowed(BotConfig cfg) => !cfg.MinorCharacter;

    /// <summary>Point d'entrée des commandes !inv, !attache, !detache et !anim.</summary>
    public static Task<string> CommandeAsync(SlSession session, string cmd, string arg, CancellationToken ct) =>
        ExecuterAsync(ct, t => cmd switch
        {
            "!inv" when arg.Equals("chercher", StringComparison.OrdinalIgnoreCase) =>
                Task.FromResult("Utilisation : !inv chercher <texte>."),
            "!inv" when arg.StartsWith("chercher ", StringComparison.OrdinalIgnoreCase) =>
                ChercherAsync(session, arg[9..].Trim(), t),
            "!inv" => ListerAsync(session, arg, t),
            "!attache" => arg.Length == 0
                ? Task.FromResult("Utilisation : !attache <dossier/objet> [@point], par exemple !attache Tenues/Soiree @hud.")
                : AttacheAsync(session, arg, t),
            "!detache" => arg.Length == 0
                ? Task.FromResult("Utilisation : !detache <dossier/objet>, ou !detache <uuid de l'objet porté>.")
                : UUID.TryParse(arg, out var uuidObjet)
                    ? Task.FromResult(DetacherParUuid(session, uuidObjet))
                    : DetacherAsync(session, arg, t),
            "!anim" when arg.Equals("stop", StringComparison.OrdinalIgnoreCase) => Task.FromResult(Posture.StopPoses(session)),
            "!anim" when arg.Length == 0 => Task.FromResult("Utilisation : !anim <dossier/animation>, ou !anim stop."),
            "!anim" => AnimerAsync(session, arg, t),
            _ => Task.FromResult("Commande d'inventaire inconnue.")
        });

    // Délai maximum et erreurs transformées en message, pour ne jamais faire tomber le programme.
    private static async Task<string> ExecuterAsync(CancellationToken ct, Func<CancellationToken, Task<string>> action)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Delai);
        try
        {
            return await action(cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return "L'inventaire ne répond pas (délai dépassé). Réessaie.";
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }
    }

    private static async Task<string> ListerAsync(SlSession session, string chemin, CancellationToken ct)
    {
        var cible = await ResoudreAsync(session.Client, chemin, ct);
        if (cible is null) return $"Je ne trouve pas « {chemin} » dans mon inventaire.";
        if (cible is not InventoryFolder dossier) return $"« {cible.Name} » est un objet, pas un dossier.";

        var contenu = await ListerDossierAsync(session.Client, dossier.UUID, ct);
        if (contenu.Count == 0) return $"Le dossier « {dossier.Name} » est vide.";

        var morceaux = contenu.Take(40).Select(x => x is InventoryFolder ? $"[{x.Name}/]" : x.Name);
        var texte = $"Dossier « {dossier.Name} » ({contenu.Count}) : " + string.Join(" | ", morceaux);
        if (contenu.Count > 40) texte += " …";
        Log.Info($"Inventaire listé : {chemin}");
        return texte.Length > 900 ? texte[..900] + " …" : texte;
    }

    /// <summary>
    /// Actions déclenchées depuis la page : porter, attacher au HUD, debout, mettre la tenue, ajouter à la tenue.
    /// « tenue » et « ajouter » exigent confirme = true (confirmation faite par la page).
    /// </summary>
    public static Task<string> ActionAsync(SlSession session, string action, string chemin, bool confirme, CancellationToken ct) =>
        ExecuterAsync(ct, t => action switch
        {
            "porter" when chemin.Length == 0 => Task.FromResult("Choisis un objet ou un dossier."),
            "porter" => CommandeAsync(session, "!attache", chemin, t),
            "hud" => CommandeAsync(session, "!attache", chemin + " @hud", t),
            "debout" => Task.FromResult(Posture.Stand(session)),
            "tenue" or "ajouter" when !confirme => Task.FromResult("Action annulée : confirmation absente."),
            "tenue" => PorterVetementsAsync(session, chemin, true, t),
            "ajouter" => PorterVetementsAsync(session, chemin, false, t),
            _ => Task.FromResult("Action inconnue.")
        });

    // Met une tenue : vêtements (remplacer = true : la tenue est remplacée ; false : ajoutés sans rien retirer)
    // et objets (attachés au même moment). Les autres types d'éléments sont signalés, pas pris.
    private static async Task<string> PorterVetementsAsync(SlSession session, string chemin, bool remplacer, CancellationToken ct)
    {
        var client = session.Client;
        var cible = await ResoudreAsync(client, chemin, ct);
        if (cible is null) return $"Je ne trouve pas « {chemin} » dans mon inventaire.";

        List<InventoryItem> tout;
        if (cible is InventoryItem un) tout = new List<InventoryItem> { un };
        else if (cible is InventoryFolder d) tout = (await ListerDossierAsync(client, d.UUID, ct)).OfType<InventoryItem>().ToList();
        else return "Cet élément ne peut pas être mis en tenue.";

        var vetements = tout.Where(i => i.AssetType is AssetType.Clothing or AssetType.Bodypart).ToList();
        var objets = tout.Where(i => i.AssetType == AssetType.Object).ToList();
        var ignores = tout.Count - vetements.Count - objets.Count;
        if (vetements.Count == 0 && objets.Count == 0)
            return $"Rien à mettre dans « {cible.Name} » (vêtements ou objets attendus).";

        if (vetements.Count > 0)
        {
            if (remplacer) await client.Appearance.ReplaceOutfitAsync(vetements);
            else client.Appearance.AddToOutfit(vetements, false);
        }
        if (objets.Count > 0)
            client.Appearance.AddAttachments(objets, remplacer, false);

        var fin = ignores > 0 ? $" {ignores} élément(s) d'un autre type ignoré(s)." : "";
        var compte = $"{vetements.Count} vêtement(s), {objets.Count} objet(s)";
        Log.Info($"Tenue {(remplacer ? "remplacée" : "complétée")} par {cible.Name} ({compte})");
        return remplacer
            ? $"Tenue remplacée par « {cible.Name} » ({compte}).{fin}"
            : $"« {cible.Name} » ajouté à la tenue ({compte}).{fin}";
    }

    // Lit « chemin [@point] ». Sans point : emplacement par défaut de l'objet. « @hud » = centre HUD.
    private static Task<string> AttacheAsync(SlSession session, string arg, CancellationToken ct)
    {
        var chemin = arg;
        string? nomPoint = null;
        var at = arg.LastIndexOf(" @", StringComparison.Ordinal);
        if (at >= 0)
        {
            chemin = arg[..at].Trim();
            nomPoint = arg[(at + 2)..].Trim();
        }
        if (chemin.Length == 0) return Task.FromResult("Utilisation : !attache <dossier/objet> [@point].");

        AttachmentPoint? point = null;
        if (nomPoint is not null)
        {
            if (!TrouverPoint(nomPoint, out var trouve))
                return Task.FromResult($"Point inconnu : « {nomPoint} ». Exemples : @hud, @HUDTopRight, @Chest.");
            point = trouve;
        }
        return AttacherAsync(session, chemin, point, ct);
    }

    // « hud » = centre HUD (HUDCenter2). Sinon le nom exact d'un point LibreMetaverse, sans tenir compte de la casse.
    private static bool TrouverPoint(string nom, out AttachmentPoint point)
    {
        if (nom.Equals("hud", StringComparison.OrdinalIgnoreCase))
        {
            point = AttachmentPoint.HUDCenter2;
            return true;
        }
        return Enum.TryParse(nom, true, out point) && Enum.IsDefined(point);
    }

    private static async Task<string> AttacherAsync(SlSession session, string chemin, AttachmentPoint? point, CancellationToken ct)
    {
        var client = session.Client;
        var cible = await ResoudreAsync(client, chemin, ct);
        if (cible is null) return $"Je ne trouve pas « {chemin} » dans mon inventaire.";
        var ou = point is null ? "" : $" sur {point}";

        if (cible is InventoryItem objet)
        {
            if (objet.AssetType != AssetType.Object) return $"« {objet.Name} » n'est pas un objet attachable.";
            client.Appearance.Attach(objet, point ?? AttachmentPoint.Default, false);
            Log.Info($"Attaché : {objet.Name}{ou}");
            return $"« {objet.Name} » attaché{ou}.";
        }

        if (cible is InventoryFolder dossier)
        {
            var objets = (await ListerDossierAsync(client, dossier.UUID, ct))
                .OfType<InventoryItem>()
                .Where(i => i.AssetType == AssetType.Object)
                .ToList();
            if (objets.Count == 0) return $"Aucun objet attachable dans « {dossier.Name} ».";
            if (point is null)
                client.Appearance.AddAttachments(objets, false, false);
            else
                foreach (var o in objets) client.Appearance.Attach(o, point.Value, false);
            Log.Info($"Attaché : {objets.Count} objet(s) depuis {dossier.Name}{ou}");
            return $"{objets.Count} objet(s) attaché(s) depuis « {dossier.Name} »{ou}.";
        }

        return $"« {chemin} » ne peut pas être attaché.";
    }

    // Retire un objet porté par son UUID : marche aussi pour les objets posés par script, absents de l'inventaire.
    private static string DetacherParUuid(SlSession session, UUID id)
    {
        var client = session.Client;
        var objet = client.Appearance.GetAttachments().FirstOrDefault(p => p.UUID == id);
        if (objet is null) return $"L'objet {id} n'est pas porté.";
        client.Appearance.Detach(id);
        Log.Info($"Détaché par UUID : {objet.Name}");
        return $"« {objet.Name} » retiré.";
    }

    private static async Task<string> DetacherAsync(SlSession session, string chemin, CancellationToken ct)
    {
        var client = session.Client;
        var cible = await ResoudreAsync(client, chemin, ct);
        if (cible is null) return $"Je ne trouve pas « {chemin} » dans mon inventaire.";

        var portes = client.Appearance.GetAttachments().ToList();

        if (cible is InventoryItem objet)
        {
            if (!portes.Any(p => p.UUID == objet.UUID)) return $"« {objet.Name} » n'est pas porté.";
            client.Appearance.Detach(objet);
            Log.Info($"Détaché : {objet.Name}");
            return $"« {objet.Name} » retiré.";
        }

        if (cible is InventoryFolder dossier)
        {
            var ids = (await ListerDossierAsync(client, dossier.UUID, ct))
                .OfType<InventoryItem>()
                .Select(i => i.UUID)
                .ToHashSet();
            var a = portes.Where(p => ids.Contains(p.UUID)).ToList();
            if (a.Count == 0) return $"Aucun objet de « {dossier.Name} » n'est porté.";
            foreach (var p in a) client.Appearance.Detach(p);
            Log.Info($"Détaché : {a.Count} objet(s) depuis {dossier.Name}");
            return $"{a.Count} objet(s) retiré(s) de « {dossier.Name} ».";
        }

        return $"« {chemin} » ne peut pas être détaché.";
    }

    private static async Task<string> AnimerAsync(SlSession session, string chemin, CancellationToken ct)
    {
        var cible = await ResoudreAsync(session.Client, chemin, ct);
        if (cible is not InventoryItem anim) return $"Je ne trouve pas l'animation « {chemin} ».";
        if (anim.AssetType != AssetType.Animation) return $"« {anim.Name} » n'est pas une animation.";
        return Posture.StartAnimation(session, anim.AssetUUID, anim.Name);
    }

    // Recherche par texte dans tout l'inventaire (parcours en largeur, borné). Pas de cache : chaque recherche relit le dossier.
    private static async Task<string> ChercherAsync(SlSession session, string texte, CancellationToken ct)
    {
        var client = session.Client;
        var racine = client.Inventory?.Store?.RootFolder
                     ?? throw new InvalidOperationException("Mon inventaire n'est pas encore chargé.");
        var file = new Queue<(InventoryFolder dossier, string chemin)>();
        file.Enqueue((racine, ""));
        var trouves = new List<string>();
        var parcourus = 0;
        var arretee = false;

        while (file.Count > 0)
        {
            if (parcourus >= MaxDossiersRecherche) { arretee = true; break; }
            var (dossier, chemin) = file.Dequeue();
            parcourus++;
            foreach (var x in await ListerDossierAsync(client, dossier.UUID, ct))
            {
                var p = chemin.Length == 0 ? x.Name : chemin + "/" + x.Name;
                if (x.Name.Contains(texte, StringComparison.OrdinalIgnoreCase))
                    trouves.Add(x is InventoryFolder ? p + "/" : p);
                if (x is InventoryFolder sous) file.Enqueue((sous, p));
            }
        }

        var fin = arretee ? ", recherche arrêtée (trop de dossiers)" : "";
        if (trouves.Count == 0) return $"Rien ne contient « {texte} » ({parcourus} dossier(s) parcouru(s){fin}).";
        var morceaux = trouves.Take(MaxResultatsRecherche).ToList();
        var msg = $"« {texte} » : {trouves.Count} résultat(s){fin} : " + string.Join(" | ", morceaux);
        if (trouves.Count > morceaux.Count) msg += " …";
        Log.Info($"Recherche inventaire « {texte} » : {trouves.Count} résultat(s)");
        return msg.Length > 900 ? msg[..900] + " …" : msg;
    }

    // Parcourt le chemin dossier par dossier. Renvoie null si un maillon n'existe pas.
    internal static async Task<InventoryBase?> ResoudreAsync(GridClient client, string chemin, CancellationToken ct)
    {
        var racine = client.Inventory?.Store?.RootFolder
                     ?? throw new InvalidOperationException("Mon inventaire n'est pas encore chargé.");
        InventoryBase courant = racine;
        var morceaux = chemin.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var m in morceaux)
        {
            if (courant is not InventoryFolder dossier) return null;
            var contenu = await ListerDossierAsync(client, dossier.UUID, ct);
            var suivant = contenu.FirstOrDefault(x => x.Name.Equals(m, StringComparison.OrdinalIgnoreCase));
            if (suivant is null) return null;
            courant = suivant;
        }
        return courant;
    }

    internal static Task<List<InventoryBase>> ListerDossierAsync(GridClient client, UUID dossier, CancellationToken ct) =>
        client.Inventory.RequestFolderContentsAsync(dossier, client.Self.AgentID, true, true, InventorySortOrder.ByName, ct);
}
