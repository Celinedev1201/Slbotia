using System.Text;
using LibreMetaverse;
using SLBot.Audio;
using SLBot.Config;
using SLBot.Memory;
using SLBot.Sl;
using SLBot.Util;

namespace SLBot.Conversation;

/// <summary>
/// Commandes réservées au propriétaire, en IM, dans le chat local ou depuis un objet
/// qui lui appartient (HUD). Les réponses partent toujours en IM privé.
/// </summary>
public sealed class OwnerCommands
{
    private BotConfig _cfg;
    private readonly ConversationManager _conv;
    private readonly MemoryStore? _memory;
    private readonly SLBot.Web.PageInventaire? _page;

    /// <summary>Config IA rechargée à chaud : les infos affichées (!statut) suivent.</summary>
    public void UpdateConfig(BotConfig cfg) => _cfg = cfg;

    /// <summary>Appelé par « !pause » : le programme se déconnecte et attend.</summary>
    public static Func<Task>? PauseRequested { get; set; }

    public OwnerCommands(BotConfig cfg, ConversationManager conv, MemoryStore? memory)
    {
        _cfg = cfg;
        _conv = conv;
        _memory = memory;
        _page = cfg.PagePort > 0
            ? new SLBot.Web.PageInventaire(cfg.PagePort, cfg.DisplayName, Inventaire.IsAllowed(cfg), Path.Combine(cfg.Folder, "cache", "hud"))
            : null;
    }

    public async Task HandleAsync(SlSession session, IncomingMessage msg, CancellationToken ct)
    {
        var text = msg.Text.Trim();
        var space = text.IndexOf(' ');
        var cmd = (space < 0 ? text : text[..space]).ToLowerInvariant();
        var arg = space < 0 ? "" : text[(space + 1)..].Trim();
        var owner = session.OwnerId;

        void Reply(string r)
        {
            // Production : toutes les réponses aux commandes du propriétaire vont dans le terminal, rien en IM.
            Log.Info($"Commande {cmd} → {r}");
        }

        switch (cmd)
        {
            case "!aide":
                Reply("Commandes : !statut, !silence, !parle, !dis <texte>, !fiche <nom>, " +
                      "!oublie <nom>, !note <nom> = <info>, !surnom <nom> = <surnom>, !intime, !family, !mode normal|family|intime, !normal, !pause, !tourne gauche|droite" +
                      (Posture.IsAllowed(_cfg) ? ", !assis [uuid de l'objet], !debout, " +
                                                 "!poseobjet liste|<n>|stop" : "") +
                      (_cfg.Music is not null ? ", !musique [flux|cable|sortie|off]" : "") +
                      (Inventaire.IsAllowed(_cfg) ? ", !inv [dossier], !inv chercher <texte>, !attache <dossier/objet> [@point], !detache <dossier/objet>, " +
                                                    "!anim <dossier/animation>, !anim stop" : ""));
                break;

            case "!tourne":
                if (!Posture.IsAllowed(_cfg)) { Reply("Commande indisponible pour ce bot."); break; }
                if (arg.Equals("gauche", StringComparison.OrdinalIgnoreCase) || arg.Equals("droite", StringComparison.OrdinalIgnoreCase))
                    Reply(await Deplacement.TournerAsync(session, arg.Equals("gauche", StringComparison.OrdinalIgnoreCase), ct));
                else
                    Reply("Utilisation : !tourne gauche ou !tourne droite.");
                break;

            case "!aller":
                if (!Posture.IsAllowed(_cfg)) { Reply("Commande indisponible pour ce bot."); break; }
                if (!UUID.TryParse(arg, out var destination) || destination == UUID.Zero)
                { Reply("Utilisation : !aller <uuid de l'objet>."); break; }
                Reply(await Deplacement.AllerAsync(session, destination, ct));
                break;

            case "!assis":
            case "!debout":
                if (!Posture.IsAllowed(_cfg)) { Reply("Commande indisponible pour ce bot."); break; }
                switch (cmd)
                {
                    case "!assis" when arg.Length == 0 || arg.Equals("sol", StringComparison.OrdinalIgnoreCase):
                        Reply(Posture.SitOnGround(session));
                        break;
                    case "!assis":
                        if (!UUID.TryParse(arg, out var seat) || seat == UUID.Zero)
                        { Reply("Utilisation : !assis <uuid de l'objet> (ou !assis tout seul pour s'asseoir par terre)."); break; }
                        Reply(await Posture.SitOnObjectAsync(session, seat, ct));
                        break;
                    case "!debout":
                        Reply(await Posture.StandAsync(session, ct));
                        break;
                }
                break;

            case "!tenues" when arg.StartsWith('@'):
                // Contenu d'un dossier de tenues pour le menu Tenues du HUD (réponse sur un canal).
                // Forme : !tenues @<canal> [chemin] ; sans chemin, la racine My Outfits.
                if (!Inventaire.IsAllowed(_cfg)) { Reply("Commande indisponible pour un personnage mineur."); break; }
                var morceauxTenues = arg[1..].Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (morceauxTenues.Length == 0 || !int.TryParse(morceauxTenues[0], out var canalTenues) || canalTenues == 0)
                { Reply("Utilisation : !tenues @<canal> [dossier] (canal non nul)."); break; }
                var cheminTenues = morceauxTenues.Length > 1 ? morceauxTenues[1] : Inventaire.DossierTenues;
                session.SayOnChannel(canalTenues, await Inventaire.ContenuTenuePourHudAsync(session, cheminTenues, ct));
                break;

            case "!tenue" when arg.Length == 0:
            case "!ajoute" when arg.Length == 0:
                Reply($"Utilisation : {cmd} <dossier de tenue>, par exemple {cmd} My Outfits/Soiree.");
                break;

            case "!tenue":
            case "!ajoute":
            {
                // Forme du HUD : !tenue @<canal> <dossier>. Le bot répond sur ce canal dès réception, puis à la fin :
                // « [tenue]|debut|dossier », « [tenue]|occupe|dossier en cours », « [tenue]|fin|résultat ».
                if (!Inventaire.IsAllowed(_cfg)) { Reply("Commande indisponible pour un personnage mineur."); break; }
                var canalFin = 0;
                if (arg.StartsWith('@'))
                {
                    var m = arg[1..].Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                    if (m.Length < 2 || !int.TryParse(m[0], out canalFin) || canalFin == 0)
                    { Reply($"Utilisation : {cmd} @<canal> <dossier de tenue> (canal non nul)."); break; }
                    arg = m[1].Trim();
                }
                var prise = false;
                void Dire(string etat, string texte)
                {
                    if (canalFin != 0) session.SayOnChannel(canalFin, $"[tenue]|{etat}|" + TextTools.Shorten(texte.Replace('|', '/'), 400));
                }
                var resultat = await Inventaire.ActionAsync(session, cmd == "!tenue" ? "tenue" : "ajouter", arg, true, ct, ok =>
                {
                    prise = ok;
                    Dire(ok ? "debut" : "occupe", ok ? arg : Inventaire.EnCours);
                });
                if (prise) Dire("fin", resultat);
                Reply(resultat);
                break;
            }

            case "!inv":
            case "!attache":
            case "!detache":
            case "!anim":
                if (!Inventaire.IsAllowed(_cfg)) { Reply("Commande indisponible pour un personnage mineur."); break; }
                Reply(await Inventaire.CommandeAsync(session, cmd, arg, ct));
                break;

            case "!musique":
            {
                var m = _cfg.Music;
                if (m is null) { Reply("L'écoute de la musique n'est pas disponible pour ce personnage."); break; }
                var a = arg.ToLowerInvariant().Replace("câble", "cable");
                Reply(a switch
                {
                    "" => m.Status(),
                    "on" or "oui" => m.Start(),
                    "off" or "non" or "stop" => m.Stop(),
                    _ when MusicListener.Sources.Contains(a) => m.Start(a),
                    _ => "Utilisation : !musique (ce que j'entends), !musique flux, !musique cable, !musique sortie, !musique off.",
                });
                break;
            }

            case "!poseobjet" when arg.StartsWith('@'):
                // Noms des poses pour le HUD : réponse sur un canal (une seule ligne, pas d'IM).
                if (!Posture.IsAllowed(_cfg)) { Reply("Commande indisponible pour ce bot."); break; }
                if (!int.TryParse(arg[1..], out var canalPoses) || canalPoses == 0)
                { Reply("Utilisation : !poseobjet @<canal> (canal non nul)."); break; }
                session.SayOnChannel(canalPoses, await PosesObjet.NomsPourHudAsync(session, ct));
                Log.Info($"Commande !poseobjet @ → canal {canalPoses}");
                break;

            case "!poseobjet":
                if (!Posture.IsAllowed(_cfg)) { Reply("Commande indisponible pour ce bot."); break; }
                Reply(await PosesObjet.CommandeAsync(session, arg, ct));
                break;

            case "!hover":
                // Hauteur de survol de l'avatar (quelques centimètres) : « !hover <mètres> », de -2.0 à 2.0 (voir Sl/HauteurVol.cs).
                if (!Inventaire.IsAllowed(_cfg)) { Reply("Commande indisponible pour un personnage mineur."); break; }
                Reply(await SLBot.Sl.HauteurVol.CommandeAsync(session, _cfg, arg, ct));
                break;

            case "!page":
                // Lien de la page d'inventaire (ce PC seulement). « !page @canal » : réponse sur ce canal, pour le HUD.
                if (!Inventaire.IsAllowed(_cfg)) { Reply("Commande indisponible pour un personnage mineur."); break; }
                if (_page is null) { Reply("Page désactivée : ajoute [page] port = 8801 (ou un autre port libre) dans config.toml, puis relance le bot."); break; }
                try
                {
                    _page.Session = session;
                    _page.Demarrer();
                }
                catch (Exception ex)
                {
                    Reply($"Impossible d'ouvrir la page sur le port {_cfg.PagePort} : {ex.Message}");
                    break;
                }
                if (arg.StartsWith('@') && int.TryParse(arg[1..], out var canalPage) && canalPage != 0)
                    session.SayOnChannel(canalPage, "[page] " + _page.Lien);
                else
                    Reply("Page d'inventaire (ce PC seulement) : " + _page.Lien + "\nPage du HUD : " + _page.LienHud);
                break;

            case "!toucher":
                // Fait cliquer le bot sur l'objet sur lequel il est assis : l'objet renvoie son menu (relais au HUD).
                if (!Inventaire.IsAllowed(_cfg)) { Reply("Commande indisponible pour un personnage mineur."); break; }
                var localObjet = session.Client.Self.SittingOn;
                var simulateur = session.Client.Network.CurrentSim;
                if (localObjet == 0 || simulateur is null) { Reply("Je ne suis assis sur aucun objet."); break; }
                await session.Client.Objects.ClickObjectAsync(simulateur, localObjet, ct);
                Log.Info($"Toucher l'objet assis (local {localObjet})");
                Reply("J'ai touché l'objet : son menu devrait apparaître dans le HUD.");
                break;

            case "!dialogue":
                if (!Inventaire.IsAllowed(_cfg)) { Reply("Commande indisponible pour un personnage mineur."); break; }
                if (arg.Length == 0)
                {
                    var actifs = session.Dialogues.Actifs();
                    Reply(actifs.Count == 0
                        ? "Aucun dialogue en attente."
                        : string.Join("\n", actifs.Select(d => $"[dialogue n°{d.Id}] « {d.Objet} » : {d.Texte} ({string.Join(" · ", d.Boutons.Select((b, i) => $"{i + 1} {b}"))})")));
                    break;
                }
                if (arg.StartsWith('@'))
                {
                    if (!int.TryParse(arg[1..], out var canalHud)) { Reply("Utilisation : !dialogue @<canal>, ou @0 pour arrêter le relais."); break; }
                    session.CanalDialogues = canalHud;
                    if (canalHud == 0) Reply("Relais des dialogues vers le HUD arrêté.");  // silencieux sinon : le HUD le redemande à chaque choix de bot
                    break;
                }
                var morceaux = arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (morceaux.Length != 2 || !int.TryParse(morceaux[0], out var idDialogue) || !int.TryParse(morceaux[1], out var numero))
                { Reply("Utilisation : !dialogue (liste), !dialogue <n°> <bouton>, ou !dialogue @<canal>."); break; }
                var dialogue = session.Dialogues.Trouver(idDialogue);
                if (dialogue is null) { Reply($"Dialogue n°{idDialogue} introuvable ou expiré."); break; }
                if (numero < 1 || numero > dialogue.Boutons.Count) { Reply($"Bouton {numero} inexistant (1 à {dialogue.Boutons.Count})."); break; }
                var libelle = dialogue.Boutons[numero - 1];
                session.Client.Self.ReplyToScriptDialog(dialogue.Canal, numero - 1, libelle, dialogue.ObjetId);
                session.Dialogues.Retirer(idDialogue);
                Log.Info($"Dialogue n°{idDialogue} : bouton « {libelle} » envoyé à « {dialogue.Objet} »");
                Reply($"Réponse envoyée : « {libelle} » à « {dialogue.Objet} ».");
                break;

            case "!solde" when arg.StartsWith('@'):
                // Solde du bot pour le HUD (réponse sur un canal, une ligne).
                if (!int.TryParse(arg[1..], out var canalSolde) || canalSolde == 0)
                { Reply("Utilisation : !solde @<canal> (canal non nul)."); break; }
                session.SayOnChannel(canalSolde, await Argent.SoldeAsync(session, ct));
                break;

            case "!envoie":
            {
                // Depuis le HUD : « !envoie <montant> @<canal> ». Les L$ ne vont qu'au propriétaire.
                var morceauxEnvoi = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (morceauxEnvoi.Length != 2 || !int.TryParse(morceauxEnvoi[0], out var montantEnvoi)
                    || !morceauxEnvoi[1].StartsWith('@') || !int.TryParse(morceauxEnvoi[1][1..], out var canalEnvoi) || canalEnvoi == 0)
                { Reply("Utilisation : !envoie <montant> @<canal>."); break; }
                session.SayOnChannel(canalEnvoi, await Argent.EnvoyerAsync(session, montantEnvoi, ct));
                break;
            }

            case "!statut" when arg.StartsWith('@'):
                // Réponse sur un canal (utilisé par le HUD) : une seule ligne, pas d'IM.
                if (!int.TryParse(arg[1..], out var canalStatut) || canalStatut == 0)
                { Reply("Utilisation : !statut @<canal> (canal non nul)."); break; }
                session.SayOnChannel(canalStatut, StatutCourt(session));
                Log.Info($"Commande !statut → canal {canalStatut}");
                break;

            case "!statut":
                Reply($"{_cfg.DisplayName} — région {session.RegionName} ({session.RegionAccessLabel}), " +
                      $"IA : {(!_cfg.AiEnabled ? "désactivée dans la config" : _conv.Silenced ? "en silence" : "active")}, " +
                      $"mode : {(_conv.IsIntime() ? $"intime ({_cfg.IntimateAi!.AiModel})" : $"normal ({_cfg.AiModel})")}, " +
                      $"demandes en cours : {_conv.PendingRequests}.");
                break;

            case "!ping":
            {
                // Le HUD envoie « !ping <canal> » : le bot répond « ping|nom|on » ou « ping|nom|off » sur ce canal.
                if (!int.TryParse(arg, out var canalPing) || canalPing == 0) { Reply("Utilisation : !ping <canal>"); break; }
                var etat = _cfg.AiEnabled && !_conv.Silenced ? "on" : "off";
                session.SayOnChannel(canalPing, $"ping|{_cfg.DisplayName}|{etat}");
                break;
            }

            case "!ia":
            {
                var voulu = arg.Trim().ToLowerInvariant();
                if (voulu is not ("on" or "off")) { Reply("Utilisation : !ia on  ou  !ia off"); break; }
                var erreur = BotConfig.EcrireIaActive(_cfg.Folder, voulu == "on");
                if (erreur is not null) { Reply(erreur); break; }
                _conv.Silenced = voulu == "off";
                Reply(voulu == "on"
                    ? "IA activée. Si elle ne répond pas, reconnecte le bot : elle se charge à la connexion."
                    : "IA désactivée. Je reste connecté sans répondre.");
                break;
            }

            case "!silence":
                _conv.Silenced = true;
                Reply("Je ne réponds plus avec l'IA. « !parle » pour reprendre.");
                break;

            case "!parle":
                _conv.Silenced = false;
                Reply(_cfg.AiEnabled ? "Je reprends la parole." : "L'IA est désactivée (réglage « IA active » du panneau).");
                break;

            case "!intime":
                if (!_conv.IntimeAvailable) { Reply("Mode intime indisponible (désactivé dans config.toml, ou personnage enfant)."); break; }
                _conv.SetMode("intime");
                Reply($"Mode intime : perspective intime, IA du menu ({_cfg.AiModel}). « !normal » pour revenir.");
                break;

            case "!family":
                _conv.SetMode("family");
                Reply("Mode family : perspective famille, IA du menu. « !normal » ou « !intime » pour changer.");
                break;

            case "!mode":
                {
                    var choix = arg.ToLowerInvariant();
                    if (choix is not ("normal" or "family" or "intime")) { Reply("Usage : !mode normal|family|intime"); break; }
                    if (choix == "intime" && !_conv.IntimeAvailable) { Reply("Mode intime indisponible (personnage enfant ou désactivé)."); break; }
                    _conv.SetMode(choix);
                    Reply($"Mode : {choix}.");
                    break;
                }

            case "!normal":
                _conv.SetMode("normal");
                Reply("Mode normal.");
                break;

            case "!dis":
                if (arg.Length == 0) { Reply("Utilisation : !dis <texte>"); break; }
                session.SayLocal(arg);
                SLBot.Memory.JournalRp.Ecrire(_cfg.Folder, _cfg.DisplayName, arg);
                break;

            case "!im":
            {
                // Depuis le HUD : « !im <uuid> <texte> ». Envoie une messagerie instantanée à cette personne.
                var imMorceaux = arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (imMorceaux.Length < 2 || !UUID.TryParse(imMorceaux[0], out var cible) || cible == UUID.Zero)
                { Reply("Utilisation : !im <uuid de la personne> <texte>"); break; }
                session.SendIm(cible, imMorceaux[1], UUID.Zero);
                break;
            }

            case "!hud":
                if (arg.StartsWith("texture ", StringComparison.OrdinalIgnoreCase))
                {
                    if (!UUID.TryParse(arg[8..].Trim(), out var idTextureHud)) { Reply("Utilisation : !hud texture <uuid de la texture>."); break; }
                    Reply(await Inventaire.TextureAsync(session, idTextureHud, ct));
                    break;
                }
                if (arg.Equals("prims", StringComparison.OrdinalIgnoreCase))
                {
                    Reply(await Inventaire.JournaliserPrimsPorteesAsync(session));
                    break;
                }
                if (arg.StartsWith("clic ", StringComparison.OrdinalIgnoreCase))
                {
                    var partiesHud = arg[5..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var cultureHud = System.Globalization.CultureInfo.InvariantCulture;
                    if (partiesHud.Length != 4 || !uint.TryParse(partiesHud[0], out var localIdHud) || !int.TryParse(partiesHud[1], out var faceHud)
                        || !float.TryParse(partiesHud[2], System.Globalization.NumberStyles.Float, cultureHud, out var uHud)
                        || !float.TryParse(partiesHud[3], System.Globalization.NumberStyles.Float, cultureHud, out var vHud))
                    { Reply("Utilisation : !hud clic <localID> <face> <u> <v>, par exemple !hud clic 123456 0 0.5 0.5."); break; }
                    Reply(await Inventaire.CliquerPrimAsync(session, localIdHud, faceHud, uHud, vHud, ct));
                    break;
                }
                // Depuis le HUD : « !hud attache » ou « !hud detache ». Même demande que la page de connexion (table commandes_hud).
                if (arg != "attache" && arg != "detache") { Reply("Utilisation : !hud attache ou !hud detache."); break; }
                Reply(BaseBots.DemanderHud(_cfg.Folder, arg)
                    ? "HUD : demande envoyée."
                    : "Aucun HUD enregistré pour ce bot : enregistre son identifiant sur la page d'abord.");
                break;

            case "!fiche":
                Reply(DescribeRecords(arg));
                break;

            case "!oublie":
            {
                var r = FindOne(arg, out var error);
                if (r is null) { Reply(error); break; }
                _memory!.Forget(r.Id);
                if (UUID.TryParse(r.Id, out var id)) _conv.ClearHistory(id);
                Reply($"Fiche de {r.BestName} effacée.");
                break;
            }

            case "!note":
            case "!surnom":
            {
                var eq = arg.IndexOf('=');
                if (eq <= 0) { Reply($"Utilisation : {cmd} <nom> = <texte>"); break; }
                var r = FindOne(arg[..eq].Trim(), out var error);
                if (r is null) { Reply(error); break; }
                var value = arg[(eq + 1)..].Trim();
                if (cmd == "!note") _memory!.AddNote(r.Id, value, fromOwner: true);
                else _memory!.AddNickname(r.Id, value);
                Reply($"C'est noté pour {r.BestName}.");
                break;
            }

            case "!pause":
                Reply("Je me déconnecte et je reste en pause. Supprime le fichier PAUSE de mon dossier pour me relancer.");
                await Task.Delay(1500, ct);
                if (PauseRequested is not null) await PauseRequested();
                break;

            default:
                Reply($"Commande inconnue : {cmd}. Tape !aide.");
                break;
        }
    }

    private string StatutCourt(SlSession session)
    {
        var p = session.Client.Self.SimPosition;
        return $"[statut] {_cfg.DisplayName} : en ligne, région {session.RegionName}, position {p.X:0}, {p.Y:0}, {p.Z:0}";
    }

    private AvatarRecord? FindOne(string query, out string error)
    {
        error = "";
        if (_memory is null) { error = "La mémoire est désactivée."; return null; }
        if (query.Length == 0) { error = "Indique un nom."; return null; }
        var found = _memory.Find(query);
        switch (found.Count)
        {
            case 0:
                error = $"Je n'ai pas de fiche pour « {query} ». (Je ne crée une fiche qu'après avoir parlé avec la personne.)";
                return null;
            case 1:
                return found[0];
            default:
                error = $"Plusieurs fiches correspondent : {string.Join(", ", found.Take(5).Select(f => f.BestName))}. Précise le nom.";
                return null;
        }
    }

    private string DescribeRecords(string query)
    {
        var r = FindOne(query, out var error);
        if (r is null) return error;
        var sb = new StringBuilder();
        sb.Append($"{r.BestName}");
        if (r.UserName.Length > 0) sb.Append($" ({r.UserName})");
        if (r.Nickname.Length > 0) sb.Append($" — surnom : « {r.Nickname} »");
        sb.Append($" — vu le {r.LastSeen:dd/MM/yyyy}");
        if (r.OwnerNotes.Count > 0) sb.Append($" — tes infos : {string.Join(" ; ", r.OwnerNotes)}");
        if (r.Notes.Count > 0) sb.Append($" — notes : {string.Join(" ; ", r.Notes)}");
        return sb.ToString();
    }
}
