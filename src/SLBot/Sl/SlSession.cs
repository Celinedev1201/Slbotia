using System.Collections.Concurrent;
using LibreMetaverse;
using LibreMetaverse.RLV;
using SLBot.Ai;
using SLBot.Config;
using SLBot.Util;

namespace SLBot.Sl;

public enum LoginOutcome
{
    Success,
    WrongCredentials,   // mauvais nom ou mot de passe : ne pas réessayer (risque de blocage du compte)
    MfaRequired,        // vérification en deux étapes demandée : arrêt, l'utilisateur doit la faire
    UserActionRequired, // conditions d'utilisation ou message important à lire dans un viewer
    AlreadyOnline,      // le compte est déjà connecté ailleurs
    Retryable,          // réseau, serveur occupé... : on réessaie plus tard
}

public sealed record IncomingMessage(
    Channel Channel,
    UUID FromId,
    string FromName,
    string Text,
    bool FromOwner,
    bool FromOwnerObject,
    UUID ImSessionId,
    float DistanceMeters);

public sealed record DisconnectInfo(NetworkManager.DisconnectType Type, string Message);

/// <summary>
/// Une session Second Life pour un bot : connexion, écoute du chat et des IM,
/// envoi de messages, politique d'acceptation (objets, permissions, amitiés, TP).
/// Une nouvelle instance est créée à chaque (re)connexion.
/// </summary>
public sealed class SlSession : IAsyncDisposable
{
    private readonly BotConfig _cfg;
    private readonly ConcurrentDictionary<UUID, (string user, string display, string legacy)> _names = new();
    private string _ownerLegacyName = "";
    private string _ownerUserName = "";
    private readonly RlvService _rlv;

    public GridClient Client { get; }
    /// Dossier du bot (sa base et ses réglages) : utilisé pour mémoriser la tenue portée.
    public string DossierBot => _cfg.Folder;
    public UUID OwnerId { get; private set; } = UUID.Zero;

    /// Moteur RLV : lit les commandes des colliers et fixe les restrictions d'envoi.
    public RlvService Rlv => _rlv;

    public event Action<IncomingMessage>? MessageReceived;
    public event Action<DisconnectInfo>? Disconnected;

    public SlSession(BotConfig cfg)
    {
        _cfg = cfg;
        Client = new GridClient();
        // RLV actif dès la création, pour tous les bots : répond à @version pour que les colliers
        // reconnaissent un viewer RLV, et applique les restrictions aux envois.
        var inventaire = Inventaire.IsAllowed(cfg);
        _rlv = new RlvService(new RlvLecture(Client, inventaire), new RlvReponses(Client, inventaire), enabled: true);

        // Vérification en deux étapes : on se présente comme un client qui la gère,
        // pour que le serveur la demande vraiment. Le bot ne la contourne jamais.
        Client.Settings.Connection.MfaEnabled = true;

        // Le bot n'affiche rien : pas besoin de garder des objets 3D en cache.
        Client.Settings.World.CachePrimitives = false;
        Client.Settings.Agent.MultipleSims = false;
    }

    // ---------------------------------------------------------------- connexion

    public async Task<(LoginOutcome outcome, string message)> LoginAsync(CancellationToken ct)
    {
        var p = Client.Network.DefaultLoginParams(_cfg.LoginFirstName, _cfg.LoginLastName, _cfg.Password,
            "SLBotIA", "1.0.0");

        // Le programme n'accepte jamais à ta place de nouvelles conditions d'utilisation
        // ni un message « critique » : si le serveur en présente, il faut se connecter
        // une fois avec un viewer pour les lire.
        p.AgreeToTos = false;
        p.ReadCritical = false;

        var start = _cfg.StartLocation;
        if (start.Equals("last", StringComparison.OrdinalIgnoreCase) || start.Equals("home", StringComparison.OrdinalIgnoreCase))
            p.Start = start.ToLowerInvariant();
        else
            p.LoginLocation = start; // format "Region/128/128/25"

        Log.Info($"Connexion de {_cfg.LoginFirstName} {_cfg.LoginLastName} (départ : {start})…");

        bool ok;
        try
        {
            ok = await Client.Network.LoginAsync(p, ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (LoginOutcome.Retryable, "délai de connexion dépassé");
        }

        if (ok)
        {
            Log.AddSecret(Client.Self.SessionID.ToString());
            SubscribeEvents();
            Log.Info($"Connecté dans la région « {Client.Network.CurrentSim?.Name ?? "?"} » " +
                     $"(classification : {RegionAccessLabel}).");
            return (LoginOutcome.Success, "");
        }

        var key = (Client.Network.LoginErrorKey ?? "").Trim().ToLowerInvariant();
        var msg = Client.Network.LoginMessage ?? "";
        var outcome = key switch
        {
            "key" => LoginOutcome.WrongCredentials,
            "mfa_challenge" => LoginOutcome.MfaRequired,
            "tos" or "critical" => LoginOutcome.UserActionRequired,
            "presence" => LoginOutcome.AlreadyOnline,
            _ => LoginOutcome.Retryable,
        };
        return (outcome, $"{msg} (code : {(key.Length > 0 ? key : "aucun")})");
    }

    /// <summary>Trouve l'UUID du propriétaire à partir de son nom (recherche faite par le serveur, donc fiable).</summary>
    public async Task ResolveOwnerAsync(CancellationToken ct)
    {
        if (_cfg.Owner.Length == 0)
        {
            Log.Warn("Aucun propriétaire dans config.toml : les commandes « ! » sont désactivées.");
            return;
        }

        if (UUID.TryParse(_cfg.Owner, out var id) && id != UUID.Zero)
        {
            OwnerId = id;
        }
        else
        {
            OwnerId = await FindAvatarIdAsync(_cfg.Owner, ct);
        }

        if (OwnerId == UUID.Zero)
        {
            Log.Warn($"Propriétaire « {_cfg.Owner} » introuvable. Mets plutôt son UUID dans config.toml. " +
                     "Les commandes « ! » sont désactivées pour cette session.");
            return;
        }

        // Nom : celui des réglages de la base, sinon celui de la fiche de cette personne. Second Life ne le donne qu'un peu plus tard.
        var nom = _cfg.OwnerDisplayName.Length > 0 ? _cfg.OwnerDisplayName
            : SLBot.Memory.BaseBots.NomAffiche(_cfg.Folder, OwnerId.ToString());
        Log.Info($"Propriétaire reconnu : {(nom.Length > 0 ? nom : "nom pas encore connu")} ({OwnerId}).");
        _ = Task.Run(() => LireNomsProprietaireAsync(nom.Length == 0, ct), ct);
    }

    // Noms du compte du propriétaire (utiles pour reconnaître ses objets) : demandés jusqu'à ce que Second Life réponde.
    private async Task LireNomsProprietaireAsync(bool journal, CancellationToken ct)
    {
        try
        {
            for (var essai = 1; essai <= 10; essai++)
            {
                var (user, display, legacy) = await GetNamesAsync(OwnerId, ct);
                if (user.Length + display.Length + legacy.Length > 0)
                {
                    _ownerUserName = user;
                    _ownerLegacyName = legacy;
                    if (journal) Log.Info($"Nom du propriétaire reçu : {(display.Length > 0 ? display : user)}.");
                    return;
                }
                await Task.Delay(TimeSpan.FromSeconds(6), ct);
            }
            Log.Warn("Noms du compte du propriétaire non reçus de Second Life : il reste reconnu par son identifiant.");
        }
        catch (OperationCanceledException) { /* déconnexion */ }
        catch (Exception ex) { Log.Warn($"Noms du propriétaire non lus : {ex.Message}"); }
    }

    /// <summary>
    /// Trouve l'UUID d'un avatar par son nom d'utilisateur (« prenom.nom » ou « prenom »).
    /// La recherche est faite par le serveur ; seule une correspondance exacte est retenue.
    /// </summary>
    public async Task<UUID> FindAvatarIdAsync(string userName, CancellationToken ct)
    {
        if (UUID.TryParse(userName.Trim(), out var direct) && direct != UUID.Zero) return direct;
        var wanted = NormalizeUserName(userName);
        try
        {
            var results = await Client.Avatars.AvatarPickerSearchAsync(userName.Trim().Replace('.', ' '), 100, ct);
            var match = results.FirstOrDefault(r =>
                NormalizeUserName(r.UserName ?? "") == wanted ||
                NormalizeUserName(r.LegacyFullName) == wanted);
            return match?.ID ?? UUID.Zero;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"Recherche de « {userName} » impossible : {ex.Message}");
            return UUID.Zero;
        }
    }

    private static string NormalizeUserName(string s)
    {
        var n = s.Trim().ToLowerInvariant().Replace(' ', '.');
        if (n.EndsWith(".resident", StringComparison.Ordinal)) n = n[..^".resident".Length];
        return n;
    }

    public async Task<(string user, string display, string legacy)> GetNamesAsync(UUID id, CancellationToken ct)
    {
        if (_names.TryGetValue(id, out var cached)) return cached;
        try
        {
            if (Client.Avatars.DisplayNamesAvailable())
            {
                var (success, names, _) = await Client.Avatars.GetDisplayNamesAsync(new List<UUID> { id }, ct);
                var n = success ? names?.FirstOrDefault(x => x.ID == id) : null;
                if (n is not null)
                {
                    var value = (n.UserName ?? "", n.DisplayName ?? "", n.LegacyFullName.Trim());
                    _names[id] = value;
                    return value;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Debug($"Noms indisponibles pour {id} : {ex.Message}");
        }
        return ("", "", "");
    }

    public SimAccess RegionAccess => Client.Network.CurrentSim?.Access ?? SimAccess.Unknown;

    public string RegionAccessLabel => RegionAccess switch
    {
        SimAccess.PG => "General",
        SimAccess.Mature => "Moderate",
        SimAccess.Adult => "Adult",
        _ => "inconnue",
    };

    public string RegionName => Client.Network.CurrentSim?.Name ?? "?";

    // ---------------------------------------------------------------- envoi

    public void SayLocal(string text)
    {
        foreach (var part in TextTools.SplitForProtocol(text))
            Client.Self.Chat(part, 0, ChatType.Normal);
    }

    /// Parle sur un canal précis (le HUD écoute ce canal pour la réponse de statut).
    public void SayOnChannel(int channel, string text)
    {
        Client.Self.Chat(text, channel, ChatType.Normal);
    }

    /// Canal fixe où chaque bot annonce sa présence ; le HUD l'écoute. Sans mot secret.
    public const int CanalAnnonce = -7431;

    /// Annonce « annonce|Nom|uuid|proprietaire » sur CanalAnnonce. Le HUD ne retient que les bots
    /// dont le propriétaire est le porteur du HUD (pas de mot secret).
    public void AnnoncerPresence()
    {
        if (!Client.Network.Connected) return;
        var nom = _cfg.DisplayName.Replace('|', '/');
        SayOnChannel(CanalAnnonce, $"annonce|{nom}|{Client.Self.AgentID}|{OwnerId}");
    }

    public void SendIm(UUID to, string text, UUID sessionId)
    {
        foreach (var part in TextTools.SplitForProtocol(text))
        {
            if (sessionId == UUID.Zero) Client.Self.InstantMessage(to, part);
            else Client.Self.InstantMessage(to, part, sessionId);
        }
    }

    /// <summary>Affiche « est en train d'écrire » dans la fenêtre d'IM de la personne.</summary>
    public void ImTyping(UUID to, UUID sessionId, bool typing)
    {
        try
        {
            Client.Self.InstantMessage(Client.Self.Name, to, string.Empty,
                sessionId == UUID.Zero ? to ^ Client.Self.AgentID : sessionId,
                typing ? InstantMessageDialog.StartTyping : InstantMessageDialog.StopTyping,
                InstantMessageOnline.Online, Client.Self.SimPosition, UUID.Zero, Array.Empty<byte>());
        }
        catch (Exception ex)
        {
            Log.Debug($"Indicateur de frappe impossible : {ex.Message}");
        }
    }

    // ---------------------------------------------------------------- événements

    private void SubscribeEvents()
    {
        Client.Self.ChatFromSimulator += OnChat;
        Client.Self.IM += OnIm;
        Client.Self.ScriptQuestion += OnScriptQuestion;
        Client.Self.ScriptDialog += OnScriptDialog;
        Client.Inventory.InventoryObjectOffered += OnInventoryOffered;
        Client.Friends.FriendshipOffered += OnFriendshipOffered;
        Client.Groups.GroupInvitation += OnGroupInvitation;
        Client.Network.Disconnected += OnDisconnected;
    }

    private async Task TraiterRlvAsync(string message, UUID source, string nom)
    {
        try
        {
            await _rlv.ProcessMessageAsync(message, new Guid(source.ToString()), nom, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Log.Error("Erreur RLV", ex);
        }
    }

    private void OnChat(object? sender, ChatEventArgs e)
    {
        try
        {
            if (e.SourceID == Client.Self.AgentID) return; // jamais répondre à soi-même
            if (string.IsNullOrWhiteSpace(e.Message)) return;
            if (e.SourceType == ChatSourceType.Object && e.Type == ChatType.OwnerSay
                && e.Message.TrimStart().StartsWith('@'))
            {
                // Commande RLV d'un objet porté (collier) : seul le moteur RLV la lit, jamais la conversation.
                _ = TraiterRlvAsync(e.Message.Trim(), e.SourceID, e.FromName);
                return;
            }
            if (e.AudibleLevel == ChatAudibleLevel.Not) return;
            if (e.Type is ChatType.StartTyping or ChatType.StopTyping or ChatType.Debug or ChatType.OwnerSay) return;

            var distance = Vector3.Distance(Client.Self.SimPosition, e.Position);

            if (e.SourceType == ChatSourceType.Agent)
            {
                MessageReceived?.Invoke(new IncomingMessage(Channel.Local, e.SourceID, e.FromName, e.Message.Trim(),
                    FromOwner: OwnerId != UUID.Zero && e.SourceID == OwnerId,
                    FromOwnerObject: false, UUID.Zero, distance));
            }
            else if (e.SourceType == ChatSourceType.Object && OwnerId != UUID.Zero && e.OwnerID == OwnerId
                     && e.Message.TrimStart().StartsWith('!'))
            {
                // Commande envoyée par un objet qui t'appartient (ton HUD, via llRegionSayTo).
                // Le propriétaire d'un objet est indiqué par le serveur : impossible à falsifier.
                MessageReceived?.Invoke(new IncomingMessage(Channel.Local, e.OwnerID, e.FromName, e.Message.Trim(),
                    FromOwner: true, FromOwnerObject: true, UUID.Zero, distance));
            }
        }
        catch (Exception ex)
        {
            Log.Error("Erreur dans la lecture du chat", ex);
        }
    }

    private void OnIm(object? sender, InstantMessageEventArgs e)
    {
        try
        {
            var im = e.IM;
            if (im.FromAgentID == Client.Self.AgentID) return;
            var fromOwner = OwnerId != UUID.Zero && im.FromAgentID == OwnerId;

            switch (im.Dialog)
            {
                case InstantMessageDialog.MessageFromAgent when !im.GroupIM:
                    if (string.IsNullOrWhiteSpace(im.Message)) return;
                    if (im.Offline == InstantMessageOnline.Offline)
                    {
                        // Message reçu pendant que le bot était déconnecté : on le note sans y répondre.
                        Log.Chat($"[IM hors ligne] {im.FromAgentName} : {im.Message}");
                        return;
                    }
                    MessageReceived?.Invoke(new IncomingMessage(Channel.Im, im.FromAgentID, im.FromAgentName,
                        im.Message.Trim(), fromOwner, FromOwnerObject: false, im.IMSessionID, 0f));
                    break;

                case InstantMessageDialog.MessageFromObject:
                    // Commande d'un objet (llInstantMessage). Non vérifié : on suppose que l'identifiant
                    // transmis est celui du propriétaire de l'objet. Sinon, la commande est simplement ignorée.
                    if (fromOwner && im.Message.TrimStart().StartsWith('!'))
                        MessageReceived?.Invoke(new IncomingMessage(Channel.Im, im.FromAgentID, im.FromAgentName,
                            im.Message.Trim(), true, true, UUID.Zero, 0f));
                    break;

                case InstantMessageDialog.RequestTeleport:
                    if (fromOwner && _cfg.AcceptTeleportFromOwner)
                    {
                        Log.Info($"Offre de téléportation de {im.FromAgentName} (propriétaire) : acceptée.");
                        Client.Self.TeleportLureRespond(im.FromAgentID, im.IMSessionID, true);
                    }
                    else
                    {
                        Log.Info($"Offre de téléportation de {im.FromAgentName} : refusée.");
                        Client.Self.TeleportLureRespond(im.FromAgentID, im.IMSessionID, false);
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Erreur dans la lecture d'un IM", ex);
        }
    }

    private void OnInventoryOffered(object? sender, InventoryObjectOfferedEventArgs e)
    {
        var fromOwner = OwnerId != UUID.Zero && e.Offer.FromAgentID == OwnerId;
        e.Accept = fromOwner;
        Log.Info($"Objet offert par {e.Offer.FromAgentName} ({e.AssetType}{(e.FromTask ? ", depuis un objet" : "")}) : " +
                 (fromOwner ? "accepté (propriétaire)." : "refusé."));
    }

    private void OnFriendshipOffered(object? sender, FriendshipOfferedEventArgs e)
    {
        Log.Info($"Demande d'amitié de {e.AgentName} : refusée.");
        try { Client.Friends.DeclineFriendship(e.AgentID, e.SessionID); }
        catch (Exception ex) { Log.Debug($"Refus d'amitié impossible : {ex.Message}"); }
    }

    private void OnGroupInvitation(object? sender, GroupInvitationEventArgs e)
    {
        e.Accept = false;
        Log.Info($"Invitation de groupe de {e.FromName} : refusée.");
    }

    /// <summary>Dialogues en attente de réponse du propriétaire.</summary>
    public DialoguesObjet Dialogues { get; } = new();

    /// <summary>Canal du HUD où relayer les dialogues (0 = pas de relais). Fixé par « !dialogue @canal ».</summary>
    public int CanalDialogues { get; set; }

    private void OnScriptDialog(object? sender, ScriptDialogEventArgs e)
    {
        var boutons = e.ButtonLabels.Select(b => b.Replace('|', '/')).ToList();
        var texte = e.Message.Replace('|', '/');
        var proprietaire = $"{e.FirstName} {e.LastName}".Trim();
        var d = Dialogues.Ajouter(e.Channel, e.ObjectID, e.ObjectName, proprietaire, texte, boutons);
        var choix = string.Join(" · ", boutons.Select((b, i) => $"{i + 1} {b}"));

        if (OwnerId != UUID.Zero)
            Log.Info($"[dialogue n°{d.Id}] « {d.Objet} » (de {proprietaire}) : {texte}\nBoutons : {choix}\n" +
                $"Réponse : « !dialogue {d.Id} <numéro> ».");

        if (CanalDialogues != 0)
        {
            var relais = "[dialogue] " + d.Id + "|" + d.Objet + "|" + texte + "|" + string.Join("|", boutons);
            SayOnChannel(CanalDialogues, relais.Length > 1000 ? relais[..1000] : relais);
        }
        Log.Info($"Dialogue n°{d.Id} de « {d.Objet} » : {boutons.Count} bouton(s)");
    }

    private void OnScriptQuestion(object? sender, ScriptQuestionEventArgs e)
    {
        var asked = e.Questions;
        var granted = ScriptPermission.None;
        string reason;

        var ownerObject = _ownerLegacyName.Length > 0 &&
                          (NormalizeUserName(e.ObjectOwnerName) == NormalizeUserName(_ownerLegacyName) ||
                           NormalizeUserName(e.ObjectOwnerName) == NormalizeUserName(_ownerUserName));

        if ((asked & ScriptPermission.Debit) != 0)
        {
            reason = "demande de débit d'argent : toujours refusée";
        }
        else if (ownerObject)
        {
            granted = asked;
            reason = "objet du propriétaire";
        }
        else if (_cfg.AcceptAnimationsFromAnyone && (asked & (ScriptPermission.TriggerAnimation | ScriptPermission.Attach)) != 0)
        {
            // Animation et attachements acceptés, même combinés à d'autres permissions ; le reste est refusé.
            granted = asked & (ScriptPermission.TriggerAnimation | ScriptPermission.Attach);
            reason = "animation et attachements acceptés, autres permissions refusées";
        }
        else
        {
            reason = "demande autre que l'animation, d'un objet qui n'est pas au propriétaire";
        }

        Log.Info($"Permission demandée par « {e.ObjectName} » (à {e.ObjectOwnerName}) : {asked} → " +
                 (granted == ScriptPermission.None ? "refusée" : $"accordée ({granted})") + $" — {reason}.");
        try
        {
            Client.Self.ScriptQuestionReply(e.Simulator, e.ItemID, e.TaskID, granted);
        }
        catch (Exception ex)
        {
            Log.Warn($"Réponse à la demande de permission impossible : {ex.Message}");
        }
    }

    private void OnDisconnected(object? sender, DisconnectedEventArgs e)
    {
        Disconnected?.Invoke(new DisconnectInfo(e.Reason, e.Message));
    }

    // ---------------------------------------------------------------- déconnexion

    public async Task LogoutAsync()
    {
        if (!Client.Network.Connected) return;
        try
        {
            Log.Info("Déconnexion propre…");
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await Client.Network.LogoutAsync(cts.Token);
        }
        catch (Exception ex)
        {
            Log.Warn($"Déconnexion incomplète : {ex.Message}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            Client.Self.ChatFromSimulator -= OnChat;
            Client.Self.IM -= OnIm;
            Client.Self.ScriptQuestion -= OnScriptQuestion;
            Client.Self.ScriptDialog -= OnScriptDialog;
            Client.Inventory.InventoryObjectOffered -= OnInventoryOffered;
            Client.Friends.FriendshipOffered -= OnFriendshipOffered;
            Client.Groups.GroupInvitation -= OnGroupInvitation;
            Client.Network.Disconnected -= OnDisconnected;
            await Client.DisposeAsync();
        }
        catch (Exception ex)
        {
            Log.Debug($"Nettoyage de session : {ex.Message}");
        }
    }
}
