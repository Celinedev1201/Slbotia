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
    private static readonly TimeSpan Delai = TimeSpan.FromSeconds(90);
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
        // Un changement de tenue a son propre délai : il ne passe pas par celui de ExecuterAsync.
        confirme && (action is "tenue" or "ajouter")
            ? PorterVetementsAsync(session, chemin, action == "tenue", ct)
            : ExecuterAsync(ct, t => action switch
        {
            "porter" when chemin.Length == 0 => Task.FromResult("Choisis un objet ou un dossier."),
            "porter" => CommandeAsync(session, "!attache", chemin, t),
            "hud" => CommandeAsync(session, "!attache", chemin + " @hud", t),
            "debout" => Task.FromResult(Posture.Stand(session)),
            "tenue" or "ajouter" => Task.FromResult("Action annulée : confirmation absente."),
            _ => Task.FromResult("Action inconnue.")
        });

    // Met une tenue (remplacer = true) ou ajoute des pièces (false). Un seul mécanisme :
    // le dossier « Current Outfit » (COF) est ce que Second Life utilise pour calculer l'apparence, et ce que la
    // bibliothèque utilise pour réaligner les objets attachés. On y met les liens de la tenue voulue, et rien d'autre.
    // Présence d'un objet : uniquement les prims attachés vus par le simulateur (AttachItemID).
    // GetAttachments() et GetWearables() sont des listes locales : elles ne prouvent rien.
    // Un seul changement de tenue (ou restauration) à la fois : les demandes suivantes sont refusées, jamais mélangées.
    private static readonly SemaphoreSlim Verrou = new(1, 1);
    private static readonly TimeSpan DelaiTenue = TimeSpan.FromMinutes(8);

    /// <summary>Suivi d'un changement : Touche = vrai dès que l'avatar ou le COF a pu être modifié.</summary>
    private sealed class Suivi { public bool Touche; }

    private static async Task<string> PorterVetementsAsync(SlSession session, string chemin, bool remplacer, CancellationToken ct)
    {
        if (!await Verrou.WaitAsync(0, CancellationToken.None))
        {
            Log.Warn($"Tenue : demande « {chemin} » refusée, un changement de tenue est déjà en cours.");
            return "Un changement de tenue est déjà en cours (ou une restauration). Attends qu'il soit fini. Rien n'a été fait.";
        }
        // Le délai de la page ou du chat ne doit jamais couper un changement au milieu : il continue jusqu'au bout.
        var travail = Task.Run(async () =>
        {
            var suivi = new Suivi();
            try
            {
                using var cts = new CancellationTokenSource(DelaiTenue);
                return await PorterVetementsCoeurAsync(session, chemin, remplacer, suivi, cts.Token);
            }
            catch (Exception ex)
            {
                var cause = ex is OperationCanceledException ? "délai dépassé" : ex.Message;
                Log.Error($"Tenue : changement « {chemin} » interrompu : {ex.GetType().Name} : {cause}");
                if (!suivi.Touche) return $"Tenue non posée : {cause}. Rien n'a été modifié.";
                if (remplacer) MarquerEchec(session, chemin);
                return $"Tenue « {chemin} » interrompue en cours de route : {cause}. Rien n'est enregistré.";
            }
            finally { Verrou.Release(); }
        });
        try { return await travail.WaitAsync(ct); }
        catch (OperationCanceledException)
        {
            return $"Changement de tenue « {chemin} » encore en cours. Le résultat sera dans le journal.";
        }
    }

    private static async Task<string> PorterVetementsCoeurAsync(SlSession session, string chemin, bool remplacer, Suivi suivi, CancellationToken ct)
    {
        var client = session.Client;
        var cible = await ResoudreAsync(client, chemin, ct);
        if (cible is null) return $"Je ne trouve pas « {chemin} » dans mon inventaire.";

        // 1. Lecture de la tenue demandée : chaque lien est remplacé par l'objet d'origine.
        List<InventoryItem> tout;
        if (cible is InventoryItem un) tout = new List<InventoryItem> { un };
        else if (cible is InventoryFolder d) tout = (await ListerDossierAsync(client, d.UUID, ct)).OfType<InventoryItem>().ToList();
        else return "Cet élément ne peut pas être mis en tenue.";

        var pieces = new List<InventoryItem>();
        var descriptions = new Dictionary<UUID, string>();
        var introuvables = new List<string>();
        var ignores = new List<string>();
        foreach (var i in tout.Where(i => i.AssetType != AssetType.LinkFolder))
        {
            var reel = await ObjetReelAsync(client, i, ct);
            if (reel is null) { introuvables.Add(i.Name); continue; }
            if (i.IsLink() && (i.Description ?? "").StartsWith('@')) descriptions[reel.UUID] = i.Description!;
            if (pieces.Any(p => p.UUID == reel.UUID)) continue;
            if (reel.AssetType is not (AssetType.Clothing or AssetType.Bodypart or AssetType.Object or AssetType.Gesture))
            {
                ignores.Add($"{reel.Name} [{reel.AssetType}]");
                continue;
            }
            // Une seule pièce de corps par type (règle de Second Life) : la première lue est gardée.
            if (reel.AssetType == AssetType.Bodypart &&
                pieces.Any(p => p.AssetType == AssetType.Bodypart && TypeVetement(p) == TypeVetement(reel)))
            {
                ignores.Add($"{reel.Name} [deuxième {TypeVetement(reel)}]");
                continue;
            }
            pieces.Add(reel);
        }
        if (ignores.Count > 0) Log.Warn($"Tenue : éléments ignorés dans « {cible.Name} » : " + string.Join(" | ", ignores) + ".");
        if (introuvables.Count > 0)
        {
            Log.Error($"Tenue : « {cible.Name} » contient des liens dont l'objet d'origine est introuvable : " + string.Join(" | ", introuvables) + ". Rien n'a été modifié.");
            return $"Tenue « {cible.Name} » non posée : objet d'origine introuvable pour {string.Join(", ", introuvables)}. Rien n'a été modifié.";
        }
        if (pieces.Count == 0) return $"Rien à mettre dans « {cible.Name} » (vêtements ou objets attendus). Rien n'a été modifié.";

        // 2. Le reset est vérifié avant de toucher à quoi que ce soit.
        InventoryItem? reset = null;
        if (remplacer)
        {
            var (erreurReset, objetReset) = await LireResetAsync(session, ct);
            if (erreurReset is not null) return $"Tenue « {cible.Name} » non posée : {erreurReset} Rien n'a été modifié.";
            reset = objetReset;
        }

        // 3. État réel : COF lu sur le serveur, et prims attachés vus par le simulateur.
        var cof = await LireCofAsync(client, ct);
        if (cof is null) return $"Tenue « {cible.Name} » non posée : le dossier Current Outfit n'a pas pu être lu. Rien n'a été modifié.";
        await AttendreAsync(client, () => PortesReels(client).Count > 0, 10, ct);
        var reels = PortesReels(client);
        foreach (var id in reels.Keys.ToList()) await ObjetAsync(client, id, ct); // noms et points connus pour la suite
        JournaliserEtat(client, "avant", cof);

        // 4. Ce qui devra être porté à la fin : la tenue, et ce qui est toléré hors tenue (HUD/AO du bot, points HUD, bridge).
        var hud = UUIDHudEnregistre(session);
        var resetId = reset?.UUID ?? UUID.Zero;
        var voulus = pieces.ToDictionary(p => p.UUID);
        var toleres = new List<string>();
        foreach (var id in reels.Keys.Concat(cof.Liens.Select(l => l.AssetUUID)).Distinct().ToList())
        {
            if (voulus.ContainsKey(id)) continue;
            var objet = await ObjetAsync(client, id, ct);
            if (remplacer && !EstTolere(client, id, hud, resetId)) continue;
            if (!remplacer && objet?.AssetType == AssetType.Bodypart &&
                pieces.Any(p => p.AssetType == AssetType.Bodypart && TypeVetement(p) == TypeVetement(objet))) continue;
            if (objet is null)
            {
                // HUD/AO à garder mais illisible : continuer le ferait partir. On s'arrête avant de toucher à quoi que ce soit.
                if (remplacer && (id == hud || cof.Liens.Any(l => l.AssetUUID == id)))
                    return $"Tenue « {cible.Name} » non posée : l'objet à garder {id} (HUD/AO) n'a pas pu être lu dans l'inventaire. Rien n'a été modifié.";
                if (remplacer) Log.Warn($"Tenue : objet HUD {id} attaché mais absent de l'inventaire (temporaire) : il peut partir au calcul d'apparence.");
                continue;
            }
            voulus[id] = objet;
            if (remplacer) toleres.Add(objet.Name);
        }
        if (toleres.Count > 0) Log.Info("Tenue : hors tenue mais gardés (HUD/AO du bot, point HUD, bridge) : " + string.Join(", ", toleres) + ".");

        // Second Life refuse un avatar sans forme, peau, yeux et cheveux : un type absent de la tenue garde la pièce actuelle.
        foreach (var type in new[] { WearableType.Shape, WearableType.Skin, WearableType.Eyes, WearableType.Hair })
        {
            if (voulus.Values.Any(v => v.AssetType == AssetType.Bodypart && TypeVetement(v) == type)) continue;
            var actuelle = cof.Liens.Select(l => EnStock(client, l.AssetUUID))
                .FirstOrDefault(o => o is not null && o.AssetType == AssetType.Bodypart && TypeVetement(o) == type);
            if (actuelle is null)
                return $"Tenue « {cible.Name} » non posée : elle ne contient pas de pièce « {type} » et aucune n'est portée. Rien n'a été modifié.";
            voulus[actuelle.UUID] = actuelle;
            Log.Warn($"Tenue : « {cible.Name} » ne contient pas de pièce « {type} » (obligatoire) : « {actuelle.Name} » reste portée.");
        }

        string Echec(string raison)
        {
            Log.Error($"Tenue NON vérifiée (« {cible.Name} ») : {raison} Rien n'est enregistré.");
            if (remplacer) MarquerEchec(session, cible.Name);
            return $"Tenue « {cible.Name} » non vérifiée : {raison} Rien n'est enregistré.";
        }

        if (remplacer)
        {
            // 5. Les anciens liens partent du COF d'abord : sinon le prochain calcul d'apparence remettrait l'ancienne tenue.
            var gestesAnciens = cof.Liens.Select(l => EnStock(client, l.AssetUUID))
                .Where(o => o is not null && o.AssetType == AssetType.Gesture && !voulus.ContainsKey(o.UUID)).Select(o => o!).DistinctBy(o => o.UUID).ToList();
            suivi.Touche = true;
            var reste = await AlignerCofAsync(client, cible, voulus, descriptions, ajouter: false, remplacer, ct);
            if (reste is not null) return Echec("anciens liens non retirés de Current Outfit : " + reste + ".");
            foreach (var g in gestesAnciens) client.Self.DeactivateGesture(g.UUID);

            // 6. Détachement réel de tout objet hors de la nouvelle tenue.
            var aRetirer = PortesReels(client).Keys.Where(id => !voulus.ContainsKey(id) && !EstTolere(client, id, hud, resetId)).ToList();
            var colles = await DetacherReelAsync(client, aRetirer, ct);
            if (colles.Count > 0) return Echec("objet(s) encore attaché(s) après 2 détachements : " + Noms(client, colles) + ".");

            // 7. Reset alpha, entre le retrait et la pose.
            if (reset is null) Log.Info("Reset alpha non configuré pour ce bot, tenue posée sans reset.");
            else if (await ResetAlphaAsync(client, reset, ct) is string erreur) return Echec(erreur);
        }

        // 8. Nouveaux liens dans le COF, puis pose des objets qui ne sont pas déjà réellement attachés.
        suivi.Touche = true;
        var manque = await AlignerCofAsync(client, cible, voulus, descriptions, ajouter: true, remplacer, ct);
        if (manque is not null) return Echec("Current Outfit ne correspond pas à la tenue : " + manque + ".");
        var nonPoses = await AttacherReelAsync(client, voulus.Values.Where(v => v.AssetType == AssetType.Object).ToList(), ct);
        if (nonPoses.Count > 0) return Echec("objet(s) non attaché(s) après 2 essais : " + Noms(client, nonPoses) + ".");
        foreach (var g in pieces.Where(p => p.AssetType == AssetType.Gesture)) client.Self.ActivateGesture(g.UUID, g.AssetUUID);

        // 9. Calcul de l'apparence par le serveur, à partir du COF.
        if (!await CalculerApparenceAsync(client, ct)) return Echec("le serveur n'a pas confirmé le calcul de l'apparence.");

        // 10. Contrôle strict, relu sur le serveur et dans le simulateur.
        List<string> Ecarts()
        {
            var portes = PortesReels(client);
            var ecarts = new List<string>();
            var absents = voulus.Values.Where(v => v.AssetType == AssetType.Object && !portes.ContainsKey(v.UUID)).Select(v => v.Name).ToList();
            if (absents.Count > 0) ecarts.Add("objet(s) non attaché(s) : " + string.Join(", ", absents));
            if (remplacer)
            {
                var enTrop = portes.Keys.Where(id => !voulus.ContainsKey(id) && !EstTolere(client, id, hud, resetId)).ToList();
                if (enTrop.Count > 0) ecarts.Add("objet(s) hors tenue encore attaché(s) : " + Noms(client, enTrop));
                var inconnus = PrimsSansIdentifiant(client);
                if (inconnus.Count > 0) ecarts.Add("objet(s) attaché(s) non identifié(s) : " + string.Join(", ", inconnus));
            }
            return ecarts;
        }
        await AttendreAsync(client, () => Ecarts().Count == 0, 20, ct);
        var cofFinal = await LireCofAsync(client, ct);
        var problemes = Ecarts();
        if (cofFinal is null) problemes.Add("Current Outfit illisible au contrôle final");
        else
        {
            JournaliserEtat(client, "après", cofFinal);
            if (EcartCof(client, cofFinal, voulus, remplacer) is string ecartCof) problemes.Add(ecartCof);
        }
        if (problemes.Count > 0) return Echec(string.Join(" ; ", problemes) + ".");
        Log.Info("Tenue : vérification OK. Current Outfit et objets réellement attachés correspondent à la tenue demandée.");

        // Mémorise la dernière tenue portée : chemin exact et nom exact, dans la base du bot.
        if (remplacer)
        {
            try { SLBot.Memory.ResetMemoire.EffacerEchec(session.DossierBot); }
            catch (Exception ex) { Log.Error("Tenue : échec précédent non effacé : " + ex.Message); }
            try { SLBot.Memory.TenueMemoire.Enregistrer(session.DossierBot, chemin, cible.Name, tout.Count); }
            catch (Exception ex) { Log.Error("Tenue : impossible de mémoriser la tenue portée : " + ex.Message); }
        }

        var fin = ignores.Count > 0 ? $" {ignores.Count} élément(s) d'un autre type ignoré(s)." : "";
        var compte = $"{pieces.Count(p => p.AssetType is AssetType.Clothing or AssetType.Bodypart)} vêtement(s), " +
                     $"{pieces.Count(p => p.AssetType == AssetType.Object)} objet(s), {pieces.Count(p => p.AssetType == AssetType.Gesture)} geste(s)";
        Log.Info($"Tenue {(remplacer ? "remplacée" : "complétée")} par {cible.Name} ({compte})");
        return remplacer
            ? $"Tenue remplacée par « {cible.Name} » ({compte}).{fin}"
            : $"« {cible.Name} » ajouté à la tenue ({compte}).{fin}";
    }

    private static void MarquerEchec(SlSession session, string nom)
    {
        try
        {
            SLBot.Memory.ResetMemoire.MarquerEchec(session.DossierBot, nom);
            Log.Warn($"Tenue : échec mémorisé pour « {nom} ». La connexion ne rejouera rien tant qu'un changement n'a pas réussi.");
        }
        catch (Exception ex) { Log.Error("Tenue : échec non mémorisé : " + ex.Message); }
    }

    /// Au retour de connexion : remet la dernière tenue portée (chemin et nom exacts, lus dans la base).
    /// Si elle manque ou a changé de nom, le journal le dit et la tenue actuelle est gardée.
    public static async Task RestaurerTenueAsync(SlSession session, CancellationToken ct)
    {
        SLBot.Memory.TenueMemoire.Tenue? memo;
        try { memo = SLBot.Memory.TenueMemoire.Lire(session.DossierBot); }
        catch (Exception ex) { Log.Error("Tenue : lecture impossible dans la base : " + ex.Message); return; }
        if (memo is null) { Log.Info("Tenue : aucune tenue mémorisée à rétablir."); return; }
        try
        {
            var echec = SLBot.Memory.ResetMemoire.LireEchec(session.DossierBot);
            if (echec is not null)
            {
                Log.Error($"Tenue : le dernier changement a échoué (« {echec} »). Rien n'est rejoué à la connexion : refaire un changement de tenue réussi.");
                return;
            }
        }
        catch (Exception ex) { Log.Error("Tenue : lecture de l'échec impossible, rien n'est rejoué : " + ex.Message); return; }
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct); // le temps que l'inventaire soit chargé
            InventoryBase? cible = null;
            for (var essai = 1; essai <= 6; essai++)
            {
                try { cible = await ResoudreAsync(session.Client, memo.Dossier, ct); break; }
                catch (InvalidOperationException) { await Task.Delay(TimeSpan.FromSeconds(5), ct); }
            }
            if (cible is null)
            {
                Log.Warn($"Tenue : « {memo.Dossier} » introuvable dans l'inventaire (ou inventaire non chargé). La tenue actuelle est gardée.");
                return;
            }
            if (cible.Name != memo.Nom)
            {
                Log.Warn($"Tenue : « {memo.Dossier} » s'appelle maintenant « {cible.Name} » (mémorisé : « {memo.Nom} »). La tenue actuelle est gardée.");
                return;
            }
            // Ne restaurer que si la liste lue est complète : même nombre de pièces qu'au moment de la mise en tenue.
            if (memo.NbElements < 0)
            {
                Log.Warn($"Tenue : « {memo.Nom} » a été mémorisée avant le contrôle du nombre de pièces. Refaire une fois cette tenue pour la mémoriser complètement. La tenue actuelle est gardée.");
                return;
            }
            var lu = -1L;
            for (var lecture = 1; lecture <= 4; lecture++)
            {
                lu = await CompterTenueAsync(session.Client, cible!, ct);
                if (lu == memo.NbElements) break;
                Log.Warn($"Tenue : lecture {lecture} de « {memo.Nom} » incomplète ({lu} pièce(s) lue(s), {memo.NbElements} attendue(s)). Nouvelle lecture dans 15 secondes.");
                if (lecture < 4) await Task.Delay(TimeSpan.FromSeconds(15), ct);
            }
            if (lu != memo.NbElements)
            {
                Log.Warn($"Tenue : écart persistant pour « {memo.Nom} » ({lu} lue(s), {memo.NbElements} attendue(s)). Restauration annulée, la tenue actuelle est gardée. Vérifier l'inventaire du bot.");
                return;
            }
            Log.Info($"Tenue : rétablissement de « {memo.Nom} » ({lu} pièce(s))…");
            Log.Info("Tenue : résultat du rétablissement : " + await PorterVetementsAsync(session, memo.Dossier, true, ct));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Log.Warn("Tenue : rétablissement interrompu (délai dépassé). La tenue actuelle est gardée.");
        }
        catch (OperationCanceledException) { /* arrêt du bot demandé */ }
        catch (Exception ex) { Log.Error("Tenue : rétablissement échoué : " + ex.Message); }
    }

    // ---- État réel -------------------------------------------------------------------------------------------

    // Objets réellement attachés : identifiant d'inventaire (AttachItemID envoyé par le simulateur) et point d'attache.
    private static Dictionary<UUID, AttachmentPoint> PortesReels(GridClient client)
    {
        var res = new Dictionary<UUID, AttachmentPoint>();
        foreach (var p in PrimsPortes(client))
        {
            var id = LibreMetaverse.Appearance.CurrentOutfitFolder.GetAttachmentItemID(p);
            if (id != UUID.Zero) res[id] = p.PrimData.AttachmentPoint;
        }
        return res;
    }

    // Prims attachés hors points HUD, sans identifiant d'inventaire : on ne peut pas dire ce que c'est.
    private static List<string> PrimsSansIdentifiant(GridClient client) =>
        PrimsPortes(client)
            .Where(p => LibreMetaverse.Appearance.CurrentOutfitFolder.GetAttachmentItemID(p) == UUID.Zero && !EstPointHud(p.PrimData.AttachmentPoint))
            .Select(p => $"prim {p.ID} sur {p.PrimData.AttachmentPoint}").ToList();

    private static List<Primitive> PrimsPortes(GridClient client)
    {
        var sim = client.Network.CurrentSim;
        var moi = client.Self.LocalID;
        if (sim is null || moi == 0) return new List<Primitive>();
        return sim.ObjectsPrimitives.Values.Where(p => p is not null && p.ParentID == moi).ToList();
    }

    private static bool EstPointHud(AttachmentPoint point) => point.ToString().StartsWith("HUD", StringComparison.Ordinal);

    private static WearableType TypeVetement(InventoryItem i) => (WearableType)(i.Flags & 0xFF);

    private static InventoryItem? EnStock(GridClient client, UUID id)
    {
        var stock = client.Inventory?.Store;
        return stock is not null && stock.Contains(id) ? stock[id] as InventoryItem : null;
    }

    // Objet d'inventaire par identifiant : stock local, sinon demandé au serveur (15 s au plus).
    private static async Task<InventoryItem?> ObjetAsync(GridClient client, UUID id, CancellationToken ct)
    {
        if (id == UUID.Zero) return null;
        if (EnStock(client, id) is InventoryItem connu) return connu;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        var lu = await client.Inventory.FetchItemAsync(id, client.Self.AgentID, cts.Token);
        ct.ThrowIfCancellationRequested();
        return lu;
    }

    private static async Task<InventoryItem?> ObjetReelAsync(GridClient client, InventoryItem i, CancellationToken ct)
    {
        if (!i.IsLink()) return i;
        var reel = await ObjetAsync(client, i.AssetUUID, ct);
        return reel is null || reel.IsLink() ? null : reel;
    }

    private static string NomDe(GridClient client, UUID id) => EnStock(client, id)?.Name ?? id.ToString();

    private static string Noms(GridClient client, IEnumerable<UUID> ids) => string.Join(", ", ids.Select(id => NomDe(client, id)));

    // Identifiant d'inventaire de l'objet HUD/AO enregistré pour ce bot, ou Zero.
    private static UUID UUIDHudEnregistre(SlSession session)
    {
        // Une lecture impossible arrête le changement avant toute modification : l'AO ne doit jamais partir par erreur.
        var id = SLBot.Memory.BaseBots.LireHud(session.DossierBot);
        return UUID.TryParse(id, out var uuid) ? uuid : UUID.Zero;
    }

    // Objet qui reste porté hors tenue : HUD/AO enregistré pour ce bot, objet sur un point HUD, bridge viewer standard.
    // Point HUD : celui du simulateur si l'objet est attaché, sinon le dernier point connu de l'inventaire.
    private static bool EstTolere(GridClient client, UUID id, UUID hud, UUID reset)
    {
        if (id == reset && reset != UUID.Zero) return false;
        if (hud != UUID.Zero && id == hud) return true;
        var objet = EnStock(client, id);
        if (PortesReels(client).TryGetValue(id, out var point)) { if (EstPointHud(point)) return true; }
        else if (objet?.AssetType == AssetType.Object && EstPointHud((AttachmentPoint)(objet.Flags & 0x7F))) return true;
        return objet?.AssetType == AssetType.Object && objet.Name.Contains("Firestorm LSL Bridge", StringComparison.OrdinalIgnoreCase);
    }

    // Attend qu'une condition soit vraie (vérifiée toutes les 0,5 s). Renvoie faux si le délai est passé.
    private static async Task<bool> AttendreAsync(GridClient client, Func<bool> condition, int secondes, CancellationToken ct)
    {
        var fin = DateTime.UtcNow.AddSeconds(secondes);
        while (true)
        {
            if (!client.Network.Connected) throw new InvalidOperationException("le bot n'est plus connecté");
            if (condition()) return true;
            if (DateTime.UtcNow >= fin) return false;
            await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
        }
    }

    private static void JournaliserEtat(GridClient client, string moment, Cof cof)
    {
        var portes = PortesReels(client);
        Log.Info($"État {moment} : {cof.Liens.Count} lien(s) dans Current Outfit (version {cof.Dossier.Version}), {portes.Count} objet(s) réellement attaché(s).");
        foreach (var l in cof.Liens)
            Log.Info($"État {moment}, lien : {l.Name} | {l.AssetUUID} | {(l.AssetType == AssetType.LinkFolder ? "dossier" : EnStock(client, l.AssetUUID) is InventoryItem o ? o.AssetType is AssetType.Clothing or AssetType.Bodypart ? TypeVetement(o).ToString() : o.AssetType.ToString() : "introuvable")}");
        foreach (var (id, point) in portes)
            Log.Info($"État {moment}, attaché : {NomDe(client, id)} | {id} | {point}");
    }

    // ---- Current Outfit (COF) --------------------------------------------------------------------------------

    private sealed record Cof(InventoryFolder Dossier, List<InventoryItem> Liens);

    // Lit le COF sur le serveur. Seuls les liens rangés directement dans ce dossier sont gardés : ce sont les seuls
    // éléments que le code pourra supprimer. Null si la lecture échoue (un COF normal n'est jamais vide).
    private static async Task<Cof?> LireCofAsync(GridClient client, CancellationToken ct)
    {
        for (var essai = 1; essai <= 3; essai++)
        {
            if (await client.Appearance.GetCurrentOutfitFolderAsync(ct) is InventoryFolder dossier)
            {
                var liens = (await ListerDossierAsync(client, dossier.UUID, ct)).OfType<InventoryItem>()
                    .Where(i => i.IsLink() && i.ParentUUID == dossier.UUID).DistinctBy(i => i.UUID).ToList();
                if (liens.Count > 0)
                {
                    foreach (var l in liens.Where(l => l.AssetType == AssetType.Link)) await ObjetAsync(client, l.AssetUUID, ct);
                    return new Cof(dossier, liens);
                }
            }
            ct.ThrowIfCancellationRequested();
            Log.Warn($"Current Outfit : lecture {essai} vide ou impossible.");
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }
        return null;
    }

    // Écart entre le COF et la tenue voulue, en clair ; null s'il n'y en a pas. Les liens de dossier ne comptent pas.
    private static string? EcartCof(GridClient client, Cof cof, Dictionary<UUID, InventoryItem> voulus, bool remplacer)
    {
        var presents = cof.Liens.Where(l => l.AssetType == AssetType.Link).Select(l => l.AssetUUID).ToList();
        var ecarts = new List<string>();
        var enTrop = presents.Where(id => !voulus.ContainsKey(id) && (remplacer || EnStock(client, id) is not null)).Distinct().ToList();
        if (enTrop.Count > 0) ecarts.Add("lien(s) hors tenue : " + Noms(client, enTrop));
        var absents = voulus.Keys.Where(id => !presents.Contains(id)).ToList();
        if (absents.Count > 0) ecarts.Add("lien(s) manquant(s) : " + Noms(client, absents));
        var doubles = presents.GroupBy(id => id).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (doubles.Count > 0) ecarts.Add("lien(s) en double : " + Noms(client, doubles));
        return ecarts.Count == 0 ? null : string.Join(" ; ", ecarts);
    }

    // Modifie le COF, le relit et recommence (3 essais). ajouter = false : retire seulement les anciens liens, sauf les
    // pièces de corps, qui ne partent qu'une fois les nouvelles en place. Renvoie ce qui ne va pas, ou null.
    private static async Task<string?> AlignerCofAsync(GridClient client, InventoryBase cible, Dictionary<UUID, InventoryItem> voulus,
        Dictionary<UUID, string> descriptions, bool ajouter, bool remplacer, CancellationToken ct)
    {
        var reste = "lecture impossible";
        for (var essai = 1; essai <= 4; essai++)
        {
            if (await LireCofAsync(client, ct) is not Cof cof) return reste;

            var retirer = new List<InventoryItem>();
            var vus = new HashSet<UUID>();
            foreach (var l in cof.Liens)
            {
                if (l.AssetType == AssetType.LinkFolder)
                {
                    if (remplacer && (l.AssetUUID != cible.UUID || !vus.Add(l.AssetUUID))) retirer.Add(l);
                }
                else if (voulus.ContainsKey(l.AssetUUID))
                {
                    if (!vus.Add(l.AssetUUID)) retirer.Add(l);
                }
                else
                {
                    var corps = EnStock(client, l.AssetUUID)?.AssetType == AssetType.Bodypart;
                    // « Ajouter » ne retire jamais rien, sauf la pièce de corps remplacée par une autre du même type.
                    if (remplacer ? ajouter || !corps : corps) retirer.Add(l);
                }
            }

            var creer = new List<(InventoryBase item, string description)>();
            if (ajouter)
            {
                var couches = new Dictionary<WearableType, int>();
                foreach (var v in voulus.Values.Where(v => !vus.Contains(v.UUID)))
                {
                    var texte = "";
                    if (v.AssetType == AssetType.Clothing && !descriptions.TryGetValue(v.UUID, out texte!))
                    {
                        // Ordre des couches au format du viewer : « @ » puis type × 100 + rang.
                        var type = TypeVetement(v);
                        var rang = couches.TryGetValue(type, out var n) ? n : voulus.Values.Count(x => x.AssetType == AssetType.Clothing && TypeVetement(x) == type && vus.Contains(x.UUID));
                        couches[type] = rang + 1;
                        texte = $"@{(int)type * 100 + rang}";
                    }
                    creer.Add((v, texte ?? ""));
                }
                if (remplacer && cible is InventoryFolder && !vus.Contains(cible.UUID)) creer.Add((cible, ""));
            }

            if (retirer.Count == 0 && creer.Count == 0) return null;
            reste = string.Join(" ; ", new[]
            {
                retirer.Count > 0 ? "à retirer : " + string.Join(", ", retirer.Select(l => l.Name)) : "",
                creer.Count > 0 ? "à ajouter : " + string.Join(", ", creer.Select(c => c.item.Name)) : ""
            }.Where(t => t.Length > 0));
            if (essai == 4) break; // 3 essais faits, le quatrième passage ne fait que relire
            Log.Info($"Current Outfit, essai {essai} : {reste}.");

            // Création d'abord : le COF n'est jamais sans forme, peau, yeux ou cheveux.
            if (creer.Count > 0) await client.Inventory.CreateLinksAsync(cof.Dossier.UUID, creer, null, ct);
            if (retirer.Count > 0) await client.Inventory.RemoveItemsAsync(retirer.Select(l => l.UUID).ToList(), ct);
            await Task.Delay(TimeSpan.FromSeconds(1.5), ct);
        }
        return reste;
    }

    // ---- Attacher et détacher pour de vrai -------------------------------------------------------------------

    // Détache et attend que le simulateur ait retiré les prims (2 essais de 15 s). Renvoie ce qui est encore attaché.
    private static async Task<List<UUID>> DetacherReelAsync(GridClient client, List<UUID> ids, CancellationToken ct)
    {
        List<UUID> Restes() { var p = PortesReels(client); return ids.Where(p.ContainsKey).ToList(); }
        for (var essai = 1; essai <= 2 && Restes().Count > 0; essai++)
        {
            Log.Info($"Retrait, essai {essai} : " + Noms(client, Restes()) + ".");
            foreach (var id in Restes()) client.Appearance.Detach(id);
            await AttendreAsync(client, () => Restes().Count == 0, 15, ct);
        }
        if (Restes().Count == 0) Log.Info($"Retrait : {ids.Count} objet(s) hors tenue, plus aucun attaché dans le simulateur.");
        return Restes();
    }

    // Attache ce qui n'est pas déjà réellement attaché (2 essais de 20 s). Renvoie ce qui manque encore.
    private static async Task<List<UUID>> AttacherReelAsync(GridClient client, List<InventoryItem> objets, CancellationToken ct)
    {
        List<InventoryItem> Manquants() { var p = PortesReels(client); return objets.Where(o => !p.ContainsKey(o.UUID)).ToList(); }
        Log.Info($"Pose : {objets.Count} objet(s) voulus, {objets.Count - Manquants().Count} déjà réellement attaché(s).");
        for (var essai = 1; essai <= 2 && Manquants().Count > 0; essai++)
        {
            var lot = Manquants();
            Log.Info($"Pose, essai {essai} : " + string.Join(", ", lot.Select(o => o.Name)) + ".");
            // Cette version de AddAttachments respecte la limite de 4 objets par paquet, et de 40 par appel.
            foreach (var partie in lot.Chunk(40))
                client.Appearance.AddAttachments(partie.Select(o => (o, AttachmentPoint.Default, false)).ToList(), false);
            await AttendreAsync(client, () => Manquants().Count == 0, 20, ct);
        }
        return Manquants().Select(o => o.UUID).ToList();
    }

    // Demande au serveur de recalculer l'apparence à partir du COF. Vrai seulement si le serveur confirme (2 essais).
    private static async Task<bool> CalculerApparenceAsync(GridClient client, CancellationToken ct)
    {
        for (var essai = 1; essai <= 2; essai++)
        {
            await LireCofAsync(client, ct); // version du COF à jour, sinon le serveur refuse le calcul
            var ok = false;
            void Fini(object? _, AppearanceSetEventArgs e) => ok = e.Success;
            client.Appearance.AppearanceSet += Fini;
            try { await client.Appearance.RequestSetAppearance(true).WaitAsync(TimeSpan.FromSeconds(90), ct); }
            catch (TimeoutException) { ok = false; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { ok = false; }
            finally { client.Appearance.AppearanceSet -= Fini; }
            Log.Info($"Apparence, essai {essai} : " + (ok ? "calcul confirmé par le serveur." : "calcul non confirmé."));
            if (ok) return true;
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
        }
        return false;
    }

    // ---- Reset alpha (réglage par bot, facultatif) -----------------------------------------------------------

    // Objet de reset configuré pour ce bot. Pas de réglage : (null, null), la tenue est posée sans reset.
    private static async Task<(string? Erreur, InventoryItem? Objet)> LireResetAsync(SlSession session, CancellationToken ct)
    {
        var reglage = SLBot.Memory.ResetMemoire.Lire(session.DossierBot);
        if (reglage is null || string.IsNullOrEmpty(reglage.Dossier) || string.IsNullOrEmpty(reglage.Objet)) return (null, null);
        string? erreur = null;
        InventoryItem? objet = null;
        if (await ResoudreAsync(session.Client, reglage.Dossier, ct) is not InventoryFolder d)
            erreur = $"dossier du reset alpha « {reglage.Dossier} » introuvable.";
        else
        {
            var trouve = (await ListerDossierAsync(session.Client, d.UUID, ct)).OfType<InventoryItem>().FirstOrDefault(i => i.Name == reglage.Objet);
            if (trouve is not null) objet = await ObjetReelAsync(session.Client, trouve, ct);
            if (objet is null) erreur = $"reset alpha « {reglage.Objet} » absent de « {reglage.Dossier} ».";
            else if (objet.AssetType != AssetType.Object) erreur = $"reset alpha « {objet.Name} » : ce n'est pas un objet à porter ({objet.AssetType}).";
        }
        if (erreur is null) return (null, objet);
        Log.Error("Tenue : " + erreur);
        return (erreur, null);
    }

    // Porte l'objet de reset, vérifie qu'il est vraiment attaché, puis attend qu'il se détache vraiment tout seul.
    // Détachement forcé en secours après 40 s (en test, il est parti seul en 4 à 28 s). Renvoie l'erreur, ou null.
    private static async Task<string?> ResetAlphaAsync(GridClient client, InventoryItem reset, CancellationToken ct)
    {
        bool Porte() => PortesReels(client).ContainsKey(reset.UUID);
        var attache = false;
        for (var essai = 1; essai <= 2 && !attache; essai++)
        {
            Log.Info($"Reset alpha : pose de « {reset.Name} » ({reset.UUID}), essai {essai}.");
            // L'attente est enregistrée avant la demande : un objet qui se détache très vite n'est pas manqué.
            var confirmation = client.Appearance.WaitForAttachmentConfirmationAsync(new[] { reset.UUID }, TimeSpan.FromSeconds(20), ct);
            client.Appearance.Attach(reset, AttachmentPoint.Default, false);
            attache = (await confirmation).Contains(reset.UUID) || Porte();
        }
        if (!attache) return $"reset alpha « {reset.Name} » jamais attaché.";

        var debut = DateTime.UtcNow;
        Log.Info($"Reset alpha : « {reset.Name} » réellement attaché, attente de son détachement.");
        await Task.Delay(TimeSpan.FromSeconds(1), ct);
        if (await AttendreAsync(client, () => !Porte(), 40, ct))
        {
            Log.Info($"Reset alpha : « {reset.Name} » détaché tout seul après {(DateTime.UtcNow - debut).TotalSeconds:0} s (vu par le simulateur).");
            return null;
        }
        Log.Warn($"Reset alpha : « {reset.Name} » encore attaché après 40 s, détachement forcé.");
        if ((await DetacherReelAsync(client, new List<UUID> { reset.UUID }, ct)).Count > 0)
            return $"reset alpha « {reset.Name} » encore attaché après détachement forcé.";
        return null;
    }

    /// Nombre de pièces lues dans un dossier (ou 1 pour un objet seul). Même règle que la mise en tenue.
    private static async Task<long> CompterTenueAsync(GridClient client, InventoryBase cible, CancellationToken ct)
    {
        if (cible is InventoryFolder d) return (await ListerDossierAsync(client, d.UUID, ct)).OfType<InventoryItem>().LongCount();
        return cible is InventoryItem ? 1 : 0;
    }

    // Lecture seule, sans clic : télécharge l'image d'une texture (UUID) en PNG, dans le dossier du bot.
    public static async Task<string> TextureAsync(SlSession session, UUID id, CancellationToken ct)
    {
        var client = session.Client;
        if (!client.Network.Connected) return "Le bot n'est pas connecté pour le moment.";
        var dossier = System.IO.Path.Combine(session.DossierBot, "textures-hud");
        System.IO.Directory.CreateDirectory(dossier);
        var cache = new SLBot.Hud.TextureCache(dossier);
        var chemin = await cache.ObtenirAsync(client, id, ct);
        if (chemin is null)
        {
            Log.Warn($"HUD texture : {id} non obtenue.");
            return "Texture non obtenue, voir le journal.";
        }
        Log.Info($"HUD texture : {id} enregistrée : {chemin}");
        return chemin;
    }

    // Test de clic, sans page, étape 1 : journalise les prims attachés à l'avatar (HUD du bot compris).
    public static Task<string> JournaliserPrimsPorteesAsync(SlSession session)
    {
        var client = session.Client;
        var sim = client.Network.CurrentSim;
        if (sim is null || !client.Network.Connected) return Task.FromResult("Le bot n'est pas connecté pour le moment.");
        var moi = client.Self.LocalID;
        var prims = sim.ObjectsPrimitives.Values.Where(p => p.ParentID == moi).OrderBy(p => p.LocalID).ToList();
        Log.Info($"HUD prims : {prims.Count} prim(s) attaché(s) à l'avatar.");
        foreach (var p in prims)
        {
            var faces = p.Textures?.FaceTextures?.Length ?? 0;
            Log.Info($"HUD prim : « {p.Properties?.Name} » localID {p.LocalID} uuid {p.ID} faces {faces} point {p.PrimData.AttachmentPoint}");
        }
        return Task.FromResult($"{prims.Count} prim(s) attaché(s) journalisé(s).");
    }

    // Test de clic, étape 2 : un seul clic sur un prim nommé (localID), face et UV donnés. Résultat journalisé.
    public static async Task<string> CliquerPrimAsync(SlSession session, uint localId, int face, float u, float v, CancellationToken ct)
    {
        var client = session.Client;
        var sim = client.Network.CurrentSim;
        if (sim is null || !client.Network.Connected) return "Le bot n'est pas connecté pour le moment.";
        var cible = sim.ObjectsPrimitives.Values.FirstOrDefault(p => p.LocalID == localId);
        if (cible is null) return $"Clic annulé : aucun prim de localID {localId}. Relance le journal des prims.";
        var uv = new Vector3(Math.Clamp(u, 0f, 1f), Math.Clamp(v, 0f, 1f), 0f);
        Log.Info($"HUD clic : « {cible.Properties?.Name} » localID {localId} face {face} u={uv.X:0.00} v={uv.Y:0.00}.");
        try
        {
            await client.Objects.ClickObjectAsync(sim, localId, uv, uv, face, Vector3.Zero, Vector3.Zero, Vector3.Zero, ct);
            Log.Info("HUD clic : envoyé. Vérifie l'alpha dans le journal et dans le viewer.");
            return "Clic envoyé.";
        }
        catch (Exception ex)
        {
            Log.Error($"HUD clic : échec : {ex.GetType().Name} : {ex.Message}");
            return "Clic en échec, voir le journal.";
        }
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

    /// Dossier des tenues : « My Outfits » (nom système de l'inventaire, chemin relatif à la racine).
    public const string DossierTenues = "My Outfits";

    /// Contenu d'un dossier de tenues pour le menu Tenues du HUD : « [dossier]|liens|Nom1|Nom2… ».
    /// liens = 1 si le dossier contient des liens (tenues), 0 sinon. Noms = sous-dossiers directs, triés.
    /// « [dossier]|err » si le chemin n'existe pas ou n'est pas dans My Outfits. Une seule lecture par appel.
    public static async Task<string> ContenuTenuePourHudAsync(SlSession session, string chemin, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var client = session.Client;
            var dansTenues = chemin.Equals(DossierTenues, StringComparison.OrdinalIgnoreCase)
                || chemin.StartsWith(DossierTenues + "/", StringComparison.OrdinalIgnoreCase);
            if (!dansTenues) return "[dossier]|err";
            var cible = await ResoudreAsync(client, chemin, cts.Token);
            if (cible is not InventoryFolder dossier) return "[dossier]|err";

            var contenu = await ListerDossierAsync(client, dossier.UUID, cts.Token);
            var liens = contenu.OfType<InventoryItem>().Any(i => i.AssetType == AssetType.Link);
            var texte = "[dossier]|" + (liens ? "1" : "0");
            var noms = contenu.OfType<InventoryFolder>()
                .Select(d => d.Name.Replace('|', '/'))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase);
            if (!liens && !noms.Any())
            {
                // Pas de sous-dossier ni de tenue en liens : le menu doit l'expliquer au lieu d'être vide.
                return "[dossier]|0|" + (contenu.Count == 0
                    ? "Dossier vide : aucune tenue ni sous-dossier ici."
                    : "Aucun sous-dossier ici : ce dossier ne contient pas de tenue en liens.");
            }
            foreach (var nom in noms)
            {
                if (texte.Length + nom.Length + 1 > 900) break;   // limite de message sur canal
                texte += "|" + nom;
            }
            return texte;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return "[dossier]|err";
        }
    }
}
