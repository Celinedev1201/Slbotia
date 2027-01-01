using System.Collections.Concurrent;
using LibreMetaverse;
using SLBot.Ai;
using SLBot.Config;
using SLBot.Memory;
using SLBot.Sl;
using SLBot.Util;

namespace SLBot.Conversation;

/// <summary>
/// Décide à quoi répondre, prépare la demande à l'IA, nettoie la réponse,
/// l'envoie dans le bon canal et met à jour la mémoire.
/// </summary>
public sealed class ConversationManager
{
    private BotConfig _cfg;
    private AiClient? _ai;
    private AiClient? _aiIntime;
    private AiClient? _aiCalme;
    private volatile bool _calme;
    private readonly MemoryStore? _memory;
    private readonly OwnerCommands _commands;

    private readonly ConcurrentDictionary<UUID, LinkedList<ChatMessage>> _history = new();
    private readonly ConcurrentDictionary<UUID, LinkedList<ChatMessage>> _historyFamily = new();
    private readonly ConcurrentDictionary<UUID, LinkedList<ChatMessage>> _historyIntime = new();
    private readonly ConcurrentDictionary<UUID, DateTime> _lastReplyTo = new();
    private readonly ConcurrentDictionary<UUID, DateTime> _lastUnavailableNotice = new();
    private readonly ConcurrentDictionary<UUID, SemaphoreSlim> _perAvatar = new();
    // Une mémoire de scène par mode (normal, family, intime). Jamais mélangées.
    private readonly Dictionary<string, SceneMemory> _scenes = new();
    private readonly CharacterSheets _sheets;
    private int _pending;
    private bool _contextWarned;
    private readonly LinkedList<string> _recentOpenings = new();

    private volatile SlSession? _session;
    private CancellationToken _ct;

    /// <summary>Coupure de l'IA à la volée (commande !silence / !parle).</summary>
    public bool Silenced { get; set; }

    // Mode intime : seulement à la main (!intime, puis !normal). Pas de bascule automatique.
    private readonly object _modeLock = new();
    private string _mode = BaseBots.ModeNormal;
    private string _reveil = "";
    private System.Threading.Timer? _battement;

    public ConversationManager(BotConfig cfg, AiClient? ai, AiClient? aiIntime, AiClient? aiCalme, MemoryStore? memory)
    {
        _cfg = cfg;
        _ai = ai;
        _aiIntime = aiIntime;
        _aiCalme = aiCalme;
        _memory = memory;
        _mode = LireMode();
        _reveil = OuvrirSession();
        _battement = new System.Threading.Timer(_ => Battement(), null, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60));
        _commands = new OwnerCommands(cfg, this, memory);
        _sheets = new CharacterSheets(cfg.Folder, cfg.SheetsMaxChars);
        if (cfg.AiEnabled) _ = _sheets.Count; // chargement initial (et message dans le journal)
    }

    public SlSession? Session => _session;

    public void Attach(SlSession session, CancellationToken ct)
    {
        _session = session;
        _ct = ct;
        session.MessageReceived += msg => _ = Task.Run(() => HandleAsync(msg));
    }

    public void Detach() => _session = null;

    /// <summary>
    /// Config IA rechargée à chaud (config.toml ou persona.txt modifié) : la connexion SL ne bouge pas.
    /// </summary>
    public void ApplyAiConfig(BotConfig cfg, AiClient? ai, AiClient? aiIntime, AiClient? aiCalme)
    {
        lock (_modeLock)
        {
            _cfg = cfg;
            _ai = ai;
            _aiIntime = aiIntime;
            _aiCalme = aiCalme;
            _commands.UpdateConfig(cfg);
        }
        // Un mode dont le modèle a disparu de la configuration revient au mode normal.
        if (aiIntime is null) SetIntime(false);
        if (aiCalme is null) SetCalme(false);
    }

    private async Task HandleAsync(IncomingMessage msg)
    {
        var session = _session;
        if (session is null) return;
        try
        {
            var modeMsg = ContexteDe(msg).Mode;
            if (msg.Channel == Channel.Local && !msg.FromOwnerObject && !msg.Text.StartsWith('!'))
                {
                    SceneDe(modeMsg).Add(msg.FromName, msg.Text, SummaryAi(), _ct);
                    SauverScene(modeMsg);
                }

            Log.Chat($"[{(msg.Channel == Channel.Im ? "IM" : "local")}] {msg.FromName} : {msg.Text}");

            // Archive : tout message vu (local ou IM), qu'il reçoive une réponse ou non. Les commandes « ! » et les objets ne comptent pas.
            if (_memory is not null && !msg.FromOwnerObject && !msg.Text.StartsWith('!') && msg.FromName != _cfg.DisplayName)
                _memory.JournaliserMessage(msg.FromId.ToString(), msg.FromName, false,
                    msg.Channel == Channel.Im ? "IM" : "local", msg.Text, modeMsg);

            // Commandes « ! » : uniquement du propriétaire (avatar ou objet lui appartenant).
            if (msg.Text.StartsWith('!'))
            {
                if (msg.FromOwner) await _commands.HandleAsync(session, msg, _ct);
                return;
            }
            if (msg.FromOwnerObject) return;

            if (IsIgnored(msg.FromName)) return;

            if (msg.Channel == Channel.Im && WantsToBeForgotten(msg.Text) && _memory is not null)
            {
                _memory.Forget(msg.FromId.ToString());
                _history.TryRemove(msg.FromId, out _);
                _historyFamily.TryRemove(msg.FromId, out _);
                _historyIntime.TryRemove(msg.FromId, out _);
                if (msg.FromOwner) Log.Info("C'est fait, j'ai effacé tout ce que je savais sur toi (propriétaire).");
                else session.SendIm(msg.FromId, "C'est fait, j'ai effacé tout ce que je savais sur toi.", msg.ImSessionId);
                Log.Info($"Fiche de {msg.FromName} effacée à sa demande.");
                return;
            }

            if (!ShouldReply(msg)) return;
            if (msg.Channel == Channel.Im && !msg.FromOwner && !_cfg.ReplyImToStrangers && !await IsKnownAsync(session, msg))
            {
                Log.Info($"IM d'une personne inconnue ({msg.FromName}) : pas de réponse (repondre_im_inconnus = false).");
                return;
            }
            await ReplyAsync(session, msg);
        }
        catch (OperationCanceledException) { /* arrêt en cours */ }
        catch (Exception ex)
        {
            Log.Error($"Erreur en traitant le message de {msg.FromName}", ex);
        }
    }

    // ------------------------------------------------------------ décision

    private bool ShouldReply(IncomingMessage msg)
    {
        if (!_cfg.AiEnabled || _ai is null || Silenced) return false;
        if (msg.Channel == Channel.Im && !_cfg.ReplyInIm) return false;
        if (msg.Channel == Channel.Local && !_cfg.ReplyInLocal) return false;

        if (_lastReplyTo.TryGetValue(msg.FromId, out var last) &&
            DateTime.UtcNow - last < TimeSpan.FromSeconds(_cfg.MinSecondsBetweenReplies))
        {
            Log.Debug($"Trop rapproché, message de {msg.FromName} ignoré.");
            return false;
        }

        // Il faut que le message contienne son prénom ou un surnom (mot entier, casse ignorée),
        // en chat local comme en IM. Sans prénom : silence. Une conversation en cours ne suffit plus.
        // Exception : en IM, le propriétaire n'a pas besoin de dire un nom (FromOwner = son identifiant, IM seulement).
        var proprietaireIm = msg.Channel == Channel.Im && msg.FromOwner;
        if (!proprietaireIm && !_cfg.CallNames.Any(n => TextTools.MentionsName(msg.Text, n))) return false;

        // File d'attente pleine (le propriétaire passe toujours).
        if (!msg.FromOwner && Volatile.Read(ref _pending) >= (msg.Channel == Channel.Im ? 4 : 3))
        {
            Log.Warn($"IA occupée, message de {msg.FromName} ignoré.");
            return false;
        }
        return true;
    }

    /// <summary>Connu = a une fiche, a été présenté par le propriétaire, ou a déjà parlé avec le bot dans le chat local.</summary>
    private async Task<bool> IsKnownAsync(SlSession session, IncomingMessage msg)
    {
        if (_memory is not null && _memory.IsKnown(msg.FromId.ToString())) return true;
        var (user, display, legacy) = await session.GetNamesAsync(msg.FromId, _ct);
        return _sheets.HasSheetFor(new[] { msg.FromName, user, display, legacy });
    }

    private bool IsIgnored(string name) =>
        _cfg.IgnoredNames.Any(n => SameAvatarName(n, name));

    /// <summary>« Alice Resident », « alice.resident » et « Alice » désignent le même compte.</summary>
    private static bool SameAvatarName(string a, string b)
    {
        static string N(string s)
        {
            var n = TextTools.Normalize(s.Trim()).Replace('.', ' ');
            return n.EndsWith(" resident", StringComparison.Ordinal) ? n[..^" resident".Length] : n;
        }
        return N(a) == N(b);
    }

    private static bool WantsToBeForgotten(string text)
    {
        var t = TextTools.Normalize(text);
        return t.Contains("oublie-moi") || t.Contains("oublie moi") || t.Contains("efface ma fiche") || t.Contains("forget me");
    }

    // ------------------------------------------------------------ réponse

    private async Task ReplyAsync(SlSession session, IncomingMessage msg)
    {
        var gate = _perAvatar.GetOrAdd(msg.FromId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(_ct);
        Interlocked.Increment(ref _pending);
        try
        {
            var maxChars = msg.Channel == Channel.Local ? _cfg.MaxLocalChars : _cfg.MaxImChars; // garde-fou enfant ; recalculé selon le mode plus bas

            // Personnage enfant : la demande ne va même pas jusqu'à l'IA.
            if (_cfg.MinorCharacter && SafetyFilter.ContainsSexualContent(msg.Text))
            {
                Send(session, msg, SafetyFilter.Deflection);
                return;
            }

            // Fiche mémoire (noms à jour, date de dernière visite)
            var speakerNames = new List<string> { msg.FromName };
            AvatarRecord? who = null;
            if (_memory is not null && _cfg.MemoryEnabled)
            {
                var previous = _memory.Get(msg.FromId.ToString());
                var (user, display, legacy) = await session.GetNamesAsync(msg.FromId, _ct);
                speakerNames.AddRange(new[] { user, display, legacy });
                who = _memory.Touch(msg.FromId.ToString(), user.Length > 0 ? user : null,
                    display.Length > 0 ? display : msg.FromName);
                if (previous is not null) _memory.CountConversation(msg.FromId.ToString(), DateTime.Now - previous.LastSeen);
                who.Conversations = Math.Max(who.Conversations, previous?.Conversations ?? 0);
                who.LastSeen = previous?.LastSeen ?? who.LastSeen;
            }

            // Corps : assis sur quoi, et objets/vêtements portés, repérés d'après les noms (avant la construction du contexte).
            var corps = await ObjetAssis.LignesCorpsAsync(session, _ct);

            var (modeCourant, lienCourant, perspective) = ContexteDe(msg);
            var whoPrompt = who?.ForMode(modeCourant == BaseBots.ModeIntime);
            var reperesTexte = ReperesPour(msg);
            var (histoireFamille, histoireNormale) = HistoiresDe(msg);
            var premier = msg.Channel == Channel.Local
                ? SceneDe(modeCourant).Snapshot().Item2.Count == 0
                : !HistoriqueDe(modeCourant).TryGetValue(msg.FromId, out var deja) || deja.Count == 0;
            var approfondi = PromptBuilder.Approfondir(msg.Text, BaseBots.RoleActif(_cfg.Folder).Noms, premier);

            (List<ChatMessage>, string, LinkedList<ChatMessage>?) Build(bool intime)
            {
                // Mode intime : consigne allégée (pas de contexte.txt, seulement les fiches de qui parle/est nommé, scène courte).
                var cfg = ModeCfg(intime);
                var maxChars = msg.Channel == Channel.Local ? cfg.MaxLocalChars : cfg.MaxImChars;
                List<ChatMessage> messages;
                string userLine;
                LinkedList<ChatMessage>? history = null;
                if (msg.Channel == Channel.Local)
                {
                    // Chat local = scène de roleplay partagée : toute la scène va dans la consigne,
                    // le dernier message (celui auquel on répond) est envoyé à part.
                    var (summary, lines) = SceneDe(modeCourant).Snapshot();
                    if (lines.Count > 0) lines.RemoveAt(lines.Count - 1);
                    if (intime) lines = lines.TakeLast(cfg.SceneLines).ToList();
                    else if (cfg.AiProvider == "ollama") lines = lines.TakeLast(8).ToList(); // modèle local : scène récente seulement
                    userLine = SceneMemory.FormatLine(msg.FromName, msg.Text, _cfg.SceneLineMaxChars);
                    var sheets = intime
                        ? _sheets.Select(speakerNames, msg.Text, Array.Empty<string>(), Array.Empty<string>())
                        : _sheets.Select(speakerNames, msg.Text, SceneDe(modeCourant).RecentSpeakers(), lines.TakeLast(6).Append(summary));
                    var system = PromptBuilder.BuildSystemPrompt(cfg, msg.Channel, whoPrompt, msg.FromOwner,
                        session.RegionAccess, summary, lines, sheets, RecentOpenings(), corps, perspective, lienCourant, reperesTexte, approfondi, histoireFamille, histoireNormale);
                    // Si tout ne tient pas dans la mémoire de travail, on retire les lignes les plus anciennes.
                    while (lines.Count > 0 && EstimateTokens(system) + EstimateTokens(userLine) + maxChars / 2 > cfg.AiContextTokens * 0.9)
                    {
                        lines.RemoveAt(0);
                        system = PromptBuilder.BuildSystemPrompt(cfg, msg.Channel, whoPrompt, msg.FromOwner,
                            session.RegionAccess, summary, lines, sheets, RecentOpenings(), corps, perspective, lienCourant, reperesTexte, approfondi, histoireFamille, histoireNormale);
                        WarnContextOnce();
                    }
                    messages = new List<ChatMessage> { new("system", system), new("user", userLine) };
                }
                else
                {
                    history = HistoriqueDe(modeCourant).GetOrAdd(msg.FromId, _ => new LinkedList<ChatMessage>());
                    List<ChatMessage> past;
                    lock (history) past = history.ToList();
                    var sheets = _sheets.Select(speakerNames, msg.Text, Array.Empty<string>(),
                        intime ? Array.Empty<string>() : past.TakeLast(4).Select(m => m.Content));
                    var system = PromptBuilder.BuildSystemPrompt(cfg, msg.Channel, whoPrompt, msg.FromOwner,
                        session.RegionAccess, "", Array.Empty<string>(), sheets, RecentOpenings(), corps, perspective, lienCourant, reperesTexte, approfondi, histoireFamille, histoireNormale);
                    messages = new List<ChatMessage> { new("system", system) };
                    while (past.Count >= 2 && EstimateTokens(system) + past.Sum(m => EstimateTokens(m.Content)) + maxChars / 2 > cfg.AiContextTokens * 0.9)
                    {
                        past.RemoveRange(0, 2);
                        WarnContextOnce();
                    }
                    messages.AddRange(past);
                    // Petit modèle local : les derniers échanges sont aussi rappelés en clair, juste avant le nouveau message.
                    if (past.Count > 0)
                    {
                        var lignes = past.TakeLast(6).Select(m =>
                        {
                            var t = m.Content.Replace("\n", " ");
                            if (t.Length > 900) t = t[..900] + "…";
                            return (m.Role == "user" ? msg.FromName : cfg.DisplayName) + " : " + t;
                        });
                        messages[0] = messages[0] with
                        {
                            Content = messages[0].Content + "\n\n=== Derniers échanges en IM avec cette personne (suis ce fil) ===\n" + string.Join("\n", lignes) + "\n",
                        };
                    }
                    userLine = msg.Text;
                    messages.Add(new ChatMessage("user", userLine));
                }
                if (EstimateTokens(messages[0].Content) > cfg.AiContextTokens * 0.9) WarnContextOnce();
                return (messages, userLine, history);
            }

            var intime = modeCourant == BaseBots.ModeIntime;
            var (messages, userLine, history) = Build(intime);
            var ai = _calme && _aiCalme is not null ? _aiCalme : _ai!;
            var modeCfg = ModeCfg(intime);
            maxChars = msg.Channel == Channel.Local ? modeCfg.MaxLocalChars : modeCfg.MaxImChars;

            if (msg.Channel == Channel.Im) session.ImTyping(msg.FromId, msg.ImSessionId, true);

            string raw;
            try
            {
                raw = await ai.CompleteAsync(messages, PromptBuilder.MaxTokensFor(maxChars), _ct, $"{modeCourant}, {(msg.Channel == Channel.Im ? "IM" : "local")}");
            }
            catch (AiException ex)
            {
                Log.Warn($"Pas de réponse de l'IA pour {msg.FromName} : {ex.Message}");
                NotifyUnavailable(session, msg);
                return;
            }
            finally
            {
                if (msg.Channel == Channel.Im) session.ImTyping(msg.FromId, msg.ImSessionId, false);
            }

            // Retour au mode normal pendant la génération : la réponse intime n'est ni envoyée ni gardée.
            if (intime && !IsIntime()) { Log.Info("Mode normal revenu pendant la réponse intime : réponse abandonnée."); return; }

            var apercu = (raw.Length > 300 ? raw[..300] + "…" : raw).Replace("\n", " ");
            Log.Info($"Réponse brute de l'IA ({raw.Length} car.) : {apercu}");

            // Pas de tirets longs : la propriétaire préfère le tiret court « - ».
            var cleaned = TextTools.CleanModelReply(raw, _cfg.DisplayName).Replace('—', '-').Replace('–', '-');
            var (text, nickname, notes) = PromptBuilder.ExtractMemoryTags(cleaned);
            if (intime) notes.Clear(); // la mémoire durable repart vers l'IA en ligne : rien d'intime dedans
            text = RemoveRepeatedOpening(text);
            text = TextTools.Shorten(text, maxChars);

            if (_cfg.MinorCharacter && SafetyFilter.ContainsSexualContent(text))
            {
                Log.Warn("Réponse bloquée par le garde-fou « personnage mineur ».");
                text = SafetyFilter.Deflection;
                nickname = null;
                notes.Clear();
            }

            if (text.Length == 0)
            {
                Log.Warn($"Réponse vide de l'IA, rien n'est envoyé (brute : {raw.Length} car.).");
                // L'échange reste dans l'historique, avec une mention, pour que la suite de la conversation ne le perde pas.
                if (history is not null)
                    lock (history)
                    {
                        history.AddLast(new ChatMessage("user", userLine));
                        history.AddLast(new ChatMessage("assistant", "(pas de réponse envoyée)"));
                        while (history.Count > _cfg.HistoryMaxExchanges * 2) history.RemoveFirst();
                    }
                return;
            }

            Send(session, msg, text);
            if (msg.Channel == Channel.Local && who is not null) _memory?.MarkMetInLocal(who.Id);

            // Journal complet de l'échange dans la base, puis résumé court (avec l'IA qui a répondu : locale si intime).
            if (who is not null && _memory is not null)
            {
                _memory.JournaliserMessage(who.Id, _cfg.DisplayName, true, msg.Channel == Channel.Im ? "IM" : "local", text, modeCourant);
                long? echange = _memory.JournaliserEchange(who.Id, msg.Channel == Channel.Im ? "IM" : "local", msg.Text, text, modeCourant);
                // Intime : pas de résumé de l'échange, car il passerait par l'IA principale (peut-être en ligne).
                if (echange is long eid && modeCourant != BaseBots.ModeIntime) _ = Task.Run(() => ResumerEchangeAsync(ai, eid, msg.Text, text));
                if (modeCourant != BaseBots.ModeIntime) _ = Task.Run(() => MettreAJourResumeAsync(ai, who.Id, msg.Text, text));
                else _ = Task.Run(() => MettreAJourResumeModeAsync(ai, msg.FromId.ToString(), msg.Text, text, modeCourant));
            }

            if (history is not null)
                lock (history)
                {
                    history.AddLast(new ChatMessage("user", userLine));
                    history.AddLast(new ChatMessage("assistant", text));
                    while (history.Count > _cfg.HistoryMaxExchanges * 2) history.RemoveFirst();
                }

            if (who is not null && _memory is not null)
            {
                // Normal et Famille : même système de notes. Intime : aucune note écrite par l'IA (elles sont déjà vidées plus haut).
                if (modeCourant != BaseBots.ModeIntime)
                {
                    if (nickname is not null) _memory.SetNickname(who.Id, nickname);
                    foreach (var n in notes.Take(1)) _memory.AddNote(who.Id, n);
                }
            }
        }
        finally
        {
            Interlocked.Decrement(ref _pending);
            gate.Release();
        }
    }

    private void Send(SlSession session, IncomingMessage msg, string text)
    {
        if (msg.Channel == Channel.Local) session.SayLocal(text);
        else session.SendIm(msg.FromId, text, msg.ImSessionId);
        _lastReplyTo[msg.FromId] = DateTime.UtcNow;
        Log.Chat($"[{(msg.Channel == Channel.Im ? "IM" : "local")}] {_cfg.DisplayName} → {msg.FromName} : {text}");
        if (msg.Channel == Channel.Local)
        {
            var modeEnvoi = ContexteDe(msg).Mode;
            SceneDe(modeEnvoi).Add(_cfg.DisplayName, text, SummaryAi(), _ct);
            SauverScene(modeEnvoi);
        }
    }

    private void NotifyUnavailable(SlSession session, IncomingMessage msg)
    {
        if (_cfg.AiUnavailableMessage.Length == 0 || msg.Channel != Channel.Im) return;
        if (_lastUnavailableNotice.TryGetValue(msg.FromId, out var t) && DateTime.UtcNow - t < TimeSpan.FromMinutes(10)) return;
        _lastUnavailableNotice[msg.FromId] = DateTime.UtcNow;
        if (msg.FromOwner) Log.Info($"IA indisponible (propriétaire) : {_cfg.AiUnavailableMessage}");
        else session.SendIm(msg.FromId, _cfg.AiUnavailableMessage, msg.ImSessionId);
    }

    /// <summary>Résumé de 3 à 4 lignes d'un échange, écrit dans la base. Sans effet si l'IA ne répond pas.</summary>
    private async Task ResumerEchangeAsync(AiClient ai, long echange, string recu, string repondu)
    {
        try
        {
            var consigne = $"Résume cet échange de chat en 3 à 4 lignes courtes, en français. {RegleRedaction()} " +
                           "Garde ce qui compte pour une prochaine conversation. Une ligne par idée, sans numéro, rien d'autre.\n\n" +
                           $"Elle dit : {recu}\nTu réponds : {repondu}";
            var reply = await ai.CompleteAsync(new List<ChatMessage> { new("user", consigne) }, 200, _ct);
            var lignes = reply.Split('\n').Select(l => l.Trim().TrimStart('-', '*', '•', ' ')).Where(l => l.Length > 2).Take(4).ToList();
            if (lignes.Count > 0) _memory?.SetResumeEchange(echange, string.Join("\n", lignes));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"Résumé d'échange impossible : {ex.Message}");
        }
    }

    /// <summary>Réécrit le résumé de la personne (10 lignes au plus) après chaque échange, en gardant les infos importantes.</summary>
    private async Task MettreAJourResumeAsync(AiClient ai, string avatarId, string recu, string repondu)
    {
        try
        {
            var who = _memory!.Get(avatarId);
            if (who is null) return;
            string jour;
            bool auto;
            using (var db = BaseBots.Ouvrir(BaseBots.Chemin(_cfg.Folder)))
            {
                if (BaseBots.IdPersonne(db, BaseBots.IdBot(db, BaseBots.NomBot(_cfg.Folder)), avatarId) is not long pid) return;
                (_, jour, auto) = BaseBots.ResumeComplet(db, pid);
            }
            if (!auto) return; // interrupteur arrêté : le résumé reste figé
            var parts = new List<string>
            {
                $"Tu tiens le résumé d'une personne qui parle avec toi. 10 lignes au plus, en français. {RegleRedaction()}",
                "Garde les informations importantes : dates, rendez-vous, concerts, projets, RP en cours, liens entre personnes, goûts.",
                "Ajoute ce qui est durable dans le nouvel échange. Retire ce qui n'est plus vrai. N'invente rien.",
                "Réponds seulement par les lignes du résumé, sans numéro.",
            };
            if (who.InfosFixes.Length > 0) parts.Add("Infos fixes (à garder telles quelles) :\n" + who.InfosFixes);
            if (who.OwnerNotes.Count > 0) parts.Add("Notes ajoutées à la main :\n" + string.Join("\n", who.OwnerNotes.Select(n => "- " + n)));
            if (who.Notes.Count > 0) parts.Add("Autres notes :\n" + string.Join("\n", who.Notes.Select(n => "- " + n)));
            if (who.Resume.Length > 0) parts.Add("Résumé actuel :\n" + who.Resume);
            parts.Add(RegleDeJour(jour));
            parts.Add($"Nouvel échange. Elle dit : {recu}\nTu réponds : {repondu}");
            var reply = await ai.CompleteAsync(new List<ChatMessage> { new("user", string.Join("\n\n", parts)) }, 400, _ct);
            var lignes = reply.Split('\n').Select(l => l.Trim().TrimStart('-', '*', '•', ' ')).Where(l => l.Length > 2).ToList();
            if (lignes.Count == 0) return;
            if (lignes.Count > 10)
            {
                // 11e ligne : le bloc part en archive, et une note de synthèse (1 ou 2 phrases) rejoint les notes, à sa place dans le temps.
                var bloc = string.Join("\n", lignes);
                _memory!.ArchiverBloc(avatarId, bloc, "synthese");
                var synthese = (await ai.CompleteAsync(new List<ChatMessage> { new("user", $"Voici le résumé d'une personne. Écris sa synthèse en 1 ou 2 phrases maximum, en français. Pour toi, écris « je » (tu es {_cfg.DisplayName}). Pour elle, son nom affiché. Réponds seulement par la synthèse.\n\n{bloc}") }, 120, _ct)).Trim();
                if (synthese.Length > 0) { _memory.AddNote(avatarId, synthese); _memory.SetResume(avatarId, ""); }
                else _memory.SetResume(avatarId, string.Join("\n", lignes.Take(10)));
                return;
            }
            _memory!.SetResume(avatarId, string.Join("\n", lignes));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"Mise à jour du résumé impossible : {ex.Message}");
        }
    }

    private async Task CompactAsync(string id)
    {
        try
        {
            var who = _memory!.Get(id);
            if (who is null || _ai is null) return;
            var reply = await _ai.CompleteAsync(PromptBuilder.BuildCompactionRequest(who, _cfg.DisplayName, _cfg.MaxNotesPerAvatar), 400, _ct);
            var notes = reply.Split('\n').Select(l => l.Trim().TrimStart('-', '*', '•', ' ')).Where(l => l.Length > 2).ToList();
            if (notes.Count == 0) return;
            _memory.ReplaceNotes(id, notes);
            Log.Info($"Mémoire résumée pour {who.BestName} : {notes.Count} note(s).");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"Résumé de mémoire impossible : {ex.Message}");
        }
    }

    // ------------------------------------------------------------ taille de la consigne

    /// <summary>Estimation prudente : environ 3 caractères par jeton en français.</summary>
    private static int EstimateTokens(string s) => s.Length / 3 + 1;

    private void WarnContextOnce()
    {
        if (_contextWarned) return;
        _contextWarned = true;
        Log.Warn($"Le personnage + la scène dépassent la mémoire de travail ({_cfg.AiContextTokens} jetons) : " +
                 "les répliques les plus anciennes sont retirées. Augmente « taille_contexte » dans config.toml si besoin.");
    }

    public void ClearScene() { lock (_scenes) foreach (var s in _scenes.Values) s.Clear(); }

    // ------------------------------------------------------------ anti-répétition

    private static string Opening(string text)
    {
        var words = TextTools.CollapseSpaces(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words.Take(7));
    }

    private List<string> RecentOpenings()
    {
        lock (_recentOpenings) return _recentOpenings.ToList();
    }

    /// <summary>Signature d'un geste d'ouverture : ses 3 premiers mots utiles, sans accents.</summary>
    private static string GestureKey(string text)
    {
        var t = TextTools.Normalize(TextTools.CollapseSpaces(text));
        if (t.StartsWith("/me ")) t = t[4..];
        var words = t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w.Trim(',', '.', ';', '!'))
            .Where(w => w.Length > 2).Take(3);
        return string.Join(' ', words);
    }

    /// <summary>
    /// Si la réponse commence par le même geste qu'une des dernières réponses,
    /// on retire ce geste (la première phrase après /me) et on garde la parole.
    /// </summary>
    private string RemoveRepeatedOpening(string text)
    {
        var key = GestureKey(text);
        bool repeated;
        lock (_recentOpenings) repeated = key.Length > 0 && _recentOpenings.Any(o => GestureKey(o) == key);
        string result = text;
        if (repeated && text.TrimStart().StartsWith("/me", StringComparison.OrdinalIgnoreCase))
        {
            var t = text.TrimStart();
            var end = t.IndexOfAny(new[] { '.', '!', '?', '«', '"' }, 3);
            if (end > 0)
            {
                var rest = t[(t[end] is '«' or '"' ? end : end + 1)..].Trim();
                if (rest.Length > 10)
                {
                    Log.Debug($"Geste d'ouverture répété retiré : {t[..Math.Min(end + 1, t.Length)]}");
                    result = rest;
                }
            }
        }
        lock (_recentOpenings)
        {
            _recentOpenings.AddLast(Opening(text));
            while (_recentOpenings.Count > 4) _recentOpenings.RemoveFirst();
        }
        return result;
    }

    public void ClearHistory(UUID id)
    {
        _history.TryRemove(id, out _);
        _historyFamily.TryRemove(id, out _);
        _historyIntime.TryRemove(id, out _);
    }

    private SceneMemory SceneDe(string mode)
    {
        lock (_scenes)
        {
            if (!_scenes.TryGetValue(mode, out var s))
            {
                s = new SceneMemory(_cfg.SceneLines, _cfg.SceneLineMaxChars, _cfg.SceneSummary, _cfg.NewSceneAfterMinutes);
                var (resume, lignes) = LireSceneBase(mode);
                s.Charger(resume, lignes);
                _scenes[mode] = s;
            }
            return s;
        }
    }

    private (string Resume, List<string> Lignes) LireSceneBase(string mode)
    {
        try
        {
            using var db = BaseBots.Ouvrir(BaseBots.Chemin(_cfg.Folder));
            return BaseBots.LireScene(db, BaseBots.IdBot(db, BaseBots.NomBot(_cfg.Folder)), mode);
        }
        catch (Exception ex)
        {
            Log.Warn($"Scène du mode {mode} non relue (base indisponible : {ex.Message})");
            return ("", new List<string>());
        }
    }

    /// <summary>Sauvegarde la scène d'un mode dans la base (survit au redémarrage).</summary>
    private void SauverScene(string mode)
    {
        try
        {
            var (resume, lignes) = SceneDe(mode).Snapshot();
            using var db = BaseBots.Ouvrir(BaseBots.Chemin(_cfg.Folder));
            BaseBots.EcrireScene(db, BaseBots.IdBot(db, BaseBots.NomBot(_cfg.Folder)), mode, resume, lignes);
        }
        catch (Exception ex) { Log.Warn($"Scène non sauvegardée : {ex.Message}"); }
    }

    /// <summary>Consigne de rédaction des résumés : « je » pour le bot, nom affiché pour la personne.</summary>
    private string RegleRedaction() =>
        $"Tu es {_cfg.DisplayName}. Écris « je » pour toi, et le nom affiché pour la personne. Jamais « l'interlocuteur », jamais une description de son apparence (regard, allure). " + RegleNomProprietaire(_cfg);

    /// <summary>Orthographe du nom du propriétaire, lue dans la base. Sans nom réglé : consigne générale.</summary>
    public static string RegleNomProprietaire(BotConfig cfg)
    {
        if (cfg.OwnerDisplayName.Length == 0)
            return "Recopie les noms exactement comme ils te sont donnés, sans les abréger ni les déformer.";
        var jamais = cfg.OwnerNameMistakes.Count == 0 ? "" : ", jamais " + string.Join(" ni ", cfg.OwnerNameMistakes.Select(n => $"« {n} »"));
        return $"Le nom de ta propriétaire est {cfg.OwnerDisplayName} : écris toujours « {cfg.OwnerDisplayName} »{jamais}.";
    }

    /// <summary>Résumé d'un mode (family ou intime), réécrit après chaque échange de ce mode. Jamais écrit dans le général.</summary>
    private async Task MettreAJourResumeModeAsync(AiClient ai, string avatarId, string recu, string repondu, string mode)
    {
        try
        {
            long personne;
            string actuel;
            string jour;
            bool auto;
            using (var db = BaseBots.Ouvrir(BaseBots.Chemin(_cfg.Folder)))
            {
                if (BaseBots.IdPersonne(db, BaseBots.IdBot(db, BaseBots.NomBot(_cfg.Folder)), avatarId) is not long p) return;
                personne = p;
                (actuel, auto) = BaseBots.ResumeModeComplet(db, p, mode);
                jour = BaseBots.ResumeModeJour(db, p, mode);
            }
            if (!auto) return; // interrupteur arrêté : le résumé de ce mode reste figé

            var parts = new List<string>
            {
                $"Tu tiens le résumé d'une personne, pour un seul mode de discussion. 10 lignes au plus, en français. {RegleRedaction()}",
                "Garde ce qui est durable dans ce mode. N'invente rien. Ne mélange rien avec les autres modes.",
                "Réponds seulement par les lignes du résumé, sans numéro.",
            };
            if (actuel.Length > 0) parts.Add("Résumé actuel de ce mode :\n" + actuel);
            parts.Add(RegleDeJour(jour));
            parts.Add($"Nouvel échange. Elle dit : {recu}\nTu réponds : {repondu}");
            var reply = await ai.CompleteAsync(new List<ChatMessage> { new("user", string.Join("\n\n", parts)) }, 400, _ct);
            var lignes = reply.Split('\n').Select(l => l.Trim().TrimStart('-', '*', '•', ' ')).Where(l => l.Length > 2).Take(10).ToList();
            if (lignes.Count == 0) return;
            using var ecriture = BaseBots.Ouvrir(BaseBots.Chemin(_cfg.Folder));
            BaseBots.EcrireResumeMode(ecriture, personne, mode, string.Join("\n", lignes), false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"Résumé du mode {mode} impossible : {ex.Message}");
        }
    }

    /// <summary>Règle d'un résumé : une seule version, réécrite après une interaction. Au-delà de 24 h, on garde l'essentiel de ce qui s'est passé.</summary>
    private static string RegleDeJour(string jour)
    {
        if (!DateTime.TryParse(jour, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var quand))
            return "Premier résumé de cette personne : écris-le à partir de l'échange.";
        return DateTime.Now - quand < TimeSpan.FromHours(24)
            ? "Le résumé actuel est récent : mets-le à jour avec le nouvel échange, sans le réécrire en entier."
            : "Plus de 24 heures se sont écoulées depuis la dernière interaction : garde dans le nouveau résumé l'essentiel de ce qui s'est passé jusque-là, écrase l'ancien, puis ajoute le nouvel échange.";
    }

    private ConcurrentDictionary<UUID, LinkedList<ChatMessage>> HistoriqueDe(string mode) =>
        mode == BaseBots.ModeIntime ? _historyIntime : mode == BaseBots.ModeFamily ? _historyFamily : _history;

    // ------------------------------------------------------------ mode intime

    public bool IntimeAvailable => _aiIntime is not null;

    /// <summary>Le résumé de scène passe par l'IA en ligne : jamais pendant le mode intime.</summary>
    private AiClient? SummaryAi() => _cfg.SceneSummary && !_calme && !IsIntime() ? _ai : null;

    private BotConfig ModeCfg(bool intime) =>
        intime ? _cfg.IntimateAi! : _calme && _cfg.CalmAi is not null ? _cfg.CalmAi : _cfg;

    public bool CalmeAvailable => _aiCalme is not null;
    public bool IsCalme => _calme;

    /// <summary>!calme / !normal. En quittant, la scène est effacée comme pour l'intime.</summary>
    public void SetCalme(bool on)
    {
        lock (_modeLock)
        {
            var was = _calme;
            _calme = on;
            // Deux modèles locaux ensemble ne tiennent pas sur la carte avec Firestorm : on décharge Gemma d'abord.
            if (on && !was && _aiCalme is not null) _ = Task.Run(async () =>
            {
                if (_aiIntime is not null) await _aiIntime.UnloadAsync(_ct);
                await _aiCalme.CheckAsync(_ct);
            });
            if (!on && was) ForgetIntimate();
        }
    }

    /// <summary>Mode intime en cours ? Seulement si activé à la main (!intime).</summary>
    public bool IsIntime()
    {
        lock (_modeLock) return _mode == BaseBots.ModeIntime;
    }

    /// <summary>Décharge Qwen puis charge Gemma : les deux ensemble débordent de la carte graphique.</summary>
    private async Task PreloadIntimeAsync()
    {
        if (_aiCalme is not null) await _aiCalme.UnloadAsync(_ct);
        await _aiIntime!.CheckAsync(_ct);
    }

    /// <summary>!intime / !normal.</summary>
    public void SetIntime(bool on) => SetMode(on ? BaseBots.ModeIntime : BaseBots.ModeNormal);

    /// <summary>!mode normal|family|intime (propriétaire) : mode courant, stocké en base.</summary>
    public void SetMode(string mode)
    {
        lock (_modeLock)
        {
            var was = _mode;
            _mode = mode;
            EcrireMode(mode);
        }
    }

    /// <summary>Démarre la session dans la base ; renvoie le texte « réveil » s'il y a eu un arrêt.</summary>
    private string OuvrirSession()
    {
        try
        {
            using var db = BaseBots.Ouvrir(BaseBots.Chemin(_cfg.Folder));
            return BaseBots.DemarrerSession(db, BaseBots.IdBot(db, BaseBots.NomBot(_cfg.Folder)), _cfg.OwnerDisplayName);
        }
        catch (Exception ex)
        {
            Log.Warn($"Session non enregistrée (base indisponible : {ex.Message})");
            return "";
        }
    }

    private void Battement()
    {
        try
        {
            using var db = BaseBots.Ouvrir(BaseBots.Chemin(_cfg.Folder));
            BaseBots.Battement(db, BaseBots.IdBot(db, BaseBots.NomBot(_cfg.Folder)));
        }
        catch (Exception ex) { Log.Warn($"Battement non enregistré : {ex.Message}"); }
    }

    /// <summary>Arrêt propre : marque la fin de session dans la base.</summary>
    public void Arreter()
    {
        _battement?.Dispose();
        try
        {
            using var db = BaseBots.Ouvrir(BaseBots.Chemin(_cfg.Folder));
            BaseBots.ArreterSession(db, BaseBots.IdBot(db, BaseBots.NomBot(_cfg.Folder)));
        }
        catch (Exception ex) { Log.Warn($"Arrêt non enregistré : {ex.Message}"); }
    }

    /// <summary>Repères de temps du prompt ; le texte « réveil » n'est donné qu'une seule fois.</summary>
    /// <summary>Histoires à la main de la personne (jamais pour le propriétaire). Vide si la base est indisponible.</summary>
    private (string Famille, string Normal) HistoiresDe(IncomingMessage msg)
    {
        if (msg.FromOwner) return ("", "");
        try
        {
            using var db = BaseBots.Ouvrir(BaseBots.Chemin(_cfg.Folder));
            var bot = BaseBots.IdBot(db, BaseBots.NomBot(_cfg.Folder));
            return BaseBots.HistoiresPour(db, bot, msg.FromId.ToString());
        }
        catch (Exception ex)
        {
            Log.Warn($"Histoires de la personne non lues (base indisponible : {ex.Message})");
            return ("", "");
        }
    }

    private string ReperesPour(IncomingMessage msg)
    {
        DateTime? dernier = _lastReplyTo.TryGetValue(msg.FromId, out var quand) ? quand : null;
        var texte = BaseBots.Reperes(dernier);
        lock (_modeLock)
        {
            if (_reveil.Length > 0)
            {
                texte = _reveil + "\n" + texte;
                _reveil = "";
            }
        }
        return texte;
    }

    private string LireMode()
    {
        try
        {
            using var db = BaseBots.Ouvrir(BaseBots.Chemin(_cfg.Folder));
            return BaseBots.ModeCourant(db, BaseBots.IdBot(db, BaseBots.NomBot(_cfg.Folder)));
        }
        catch (Exception ex)
        {
            Log.Warn($"Mode lu par défaut, normal (base indisponible : {ex.Message})");
            return BaseBots.ModeNormal;
        }
    }

    private void EcrireMode(string mode)
    {
        try
        {
            using var db = BaseBots.Ouvrir(BaseBots.Chemin(_cfg.Folder));
            BaseBots.EcrireModeCourant(db, BaseBots.IdBot(db, BaseBots.NomBot(_cfg.Folder)), mode);
        }
        catch (Exception ex)
        {
            Log.Warn($"Mode non enregistré en base : {ex.Message}");
        }
    }

    /// <summary>Intime : le propriétaire seul. Toute autre personne est en Family ou en Normal, quel que soit le mode en cours.</summary>
    public static string ModePour(bool proprietaire, string modeCourant, bool intimeDisponible, string lien, string impose) =>
        proprietaire
            ? (modeCourant == BaseBots.ModeIntime && !intimeDisponible ? BaseBots.ModeNormal : modeCourant)
            : lien == "famille" || impose == BaseBots.ModeFamily ? BaseBots.ModeFamily : BaseBots.ModeNormal;

    /// <summary>
    /// Mode, lien et perspective pour une réponse. Le propriétaire suit le mode courant (intime possible).
    /// Les autres : Family si la personne est de la famille ou si son mode est imposé, sinon Normal.
    /// </summary>
    private (string Mode, string Lien, string Perspective) ContexteDe(IncomingMessage msg)
    {
        try
        {
            using var db = BaseBots.Ouvrir(BaseBots.Chemin(_cfg.Folder));
            var bot = BaseBots.IdBot(db, BaseBots.NomBot(_cfg.Folder));
            var lien = "autre";
            var impose = "";
            if (!msg.FromOwner) (lien, impose) = BaseBots.LienPersonne(db, bot, msg.FromId.ToString());
            var mode = ModePour(msg.FromOwner, _mode, _cfg.IntimateAi is not null, lien, impose);
            // Profil du mode : Normal et Family viennent du rôle ; Intime vient de la fiche du propriétaire uniquement.
            var role = BaseBots.RoleActif(_cfg.Folder);
            var perspective = mode == BaseBots.ModeIntime
                ? (BaseBots.IdPersonne(db, bot, msg.FromId.ToString()) is long pIntime ? BaseBots.ProfilIntime(db, pIntime) : "")
                : mode == BaseBots.ModeFamily ? role.Family : role.Normal;
            if (mode == BaseBots.ModeIntime && BaseBots.IdPersonne(db, bot, msg.FromId.ToString()) is long pid)
            {
                var (resumeMode, _) = BaseBots.ResumeModeComplet(db, pid, mode);
                if (resumeMode.Length > 0) perspective += "\n\nRésumé de ce mode pour cette personne :\n" + resumeMode;
            }
            // En mode Family, la règle « jamais de sexuel ni amoureux » s'applique à toute réponse, quel que soit le lien.
            return (mode, mode == BaseBots.ModeFamily ? "famille" : lien, perspective);
        }
        catch (Exception ex)
        {
            Log.Warn($"Mode et perspective par défaut, normal (base indisponible : {ex.Message})");
            return (BaseBots.ModeNormal, "autre", "");
        }
    }

    /// <summary>Rien de la scène intime ne doit repartir vers l'IA en ligne.</summary>
    private void ForgetIntimate()
    {
        SceneDe(BaseBots.ModeIntime).Clear();
        _historyIntime.Clear();
        lock (_recentOpenings) _recentOpenings.Clear();
    }
    public int PendingRequests => Volatile.Read(ref _pending);
}
