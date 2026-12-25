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
    private readonly ConcurrentDictionary<UUID, DateTime> _lastReplyTo = new();
    private readonly ConcurrentDictionary<UUID, DateTime> _lastUnavailableNotice = new();
    private readonly ConcurrentDictionary<UUID, SemaphoreSlim> _perAvatar = new();
    private readonly SceneMemory _scene;
    private readonly CharacterSheets _sheets;
    private int _pending;
    private bool _contextWarned;
    private readonly LinkedList<string> _recentOpenings = new();

    private volatile SlSession? _session;
    private CancellationToken _ct;

    /// <summary>Coupure de l'IA à la volée (commande !silence / !parle).</summary>
    public bool Silenced { get; set; }

    // Mode intime : !intime (jusqu'à !normal) ou automatique (mots explicites, pendant IntimateAutoMinutes).
    private readonly object _modeLock = new();
    private bool _intimeManual;
    private DateTime _intimeAutoUntil = DateTime.MinValue;

    public ConversationManager(BotConfig cfg, AiClient? ai, AiClient? aiIntime, AiClient? aiCalme, MemoryStore? memory)
    {
        _cfg = cfg;
        _ai = ai;
        _aiIntime = aiIntime;
        _aiCalme = aiCalme;
        _memory = memory;
        _commands = new OwnerCommands(cfg, this, memory);
        _scene = new SceneMemory(cfg.SceneLines, cfg.SceneLineMaxChars, cfg.SceneSummary, cfg.NewSceneAfterMinutes);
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
            // Avant d'entrer dans la scène : un message explicite fait basculer en local AVANT tout appel en ligne.
            if (!msg.Text.StartsWith('!')) NoteExplicit(msg.Text);
            if (msg.Channel == Channel.Local && !msg.FromOwnerObject && !msg.Text.StartsWith('!'))
                _scene.Add(msg.FromName, msg.Text, SummaryAi(), _ct);

            Log.Chat($"[{(msg.Channel == Channel.Im ? "IM" : "local")}] {msg.FromName} : {msg.Text}");

            // Archive : tout message vu (local ou IM), qu'il reçoive une réponse ou non. Les commandes « ! » et les objets ne comptent pas.
            if (_memory is not null && !msg.FromOwnerObject && !msg.Text.StartsWith('!') && msg.FromName != _cfg.DisplayName)
                _memory.JournaliserMessage(msg.FromId.ToString(), msg.FromName, false,
                    msg.Channel == Channel.Im ? "IM" : "local", msg.Text);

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
                session.SendIm(msg.FromId, "C'est fait, j'ai effacé tout ce que je savais sur toi.", msg.ImSessionId);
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

    /// <summary>« Svab Resident », « svab.resident » et « Svab » désignent le même compte.</summary>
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
                    var (summary, lines) = _scene.Snapshot();
                    if (lines.Count > 0) lines.RemoveAt(lines.Count - 1);
                    if (intime) lines = lines.TakeLast(cfg.SceneLines).ToList();
                    userLine = SceneMemory.FormatLine(msg.FromName, msg.Text, _cfg.SceneLineMaxChars);
                    var sheets = intime
                        ? _sheets.Select(speakerNames, msg.Text, Array.Empty<string>(), Array.Empty<string>())
                        : _sheets.Select(speakerNames, msg.Text, _scene.RecentSpeakers(), lines.TakeLast(6).Append(summary));
                    var system = PromptBuilder.BuildSystemPrompt(cfg, msg.Channel, who, msg.FromOwner,
                        session.RegionAccess, summary, lines, sheets, RecentOpenings(), corps);
                    // Si tout ne tient pas dans la mémoire de travail, on retire les lignes les plus anciennes.
                    while (lines.Count > 0 && EstimateTokens(system) + EstimateTokens(userLine) + maxChars / 2 > cfg.AiContextTokens * 0.9)
                    {
                        lines.RemoveAt(0);
                        system = PromptBuilder.BuildSystemPrompt(cfg, msg.Channel, who, msg.FromOwner,
                            session.RegionAccess, summary, lines, sheets, RecentOpenings(), corps);
                        WarnContextOnce();
                    }
                    messages = new List<ChatMessage> { new("system", system), new("user", userLine) };
                }
                else
                {
                    history = _history.GetOrAdd(msg.FromId, _ => new LinkedList<ChatMessage>());
                    List<ChatMessage> past;
                    lock (history) past = history.ToList();
                    var sheets = _sheets.Select(speakerNames, msg.Text, Array.Empty<string>(),
                        intime ? Array.Empty<string>() : past.TakeLast(4).Select(m => m.Content));
                    var system = PromptBuilder.BuildSystemPrompt(cfg, msg.Channel, who, msg.FromOwner,
                        session.RegionAccess, "", Array.Empty<string>(), sheets, RecentOpenings(), corps);
                    messages = new List<ChatMessage> { new("system", system) };
                    while (past.Count >= 2 && EstimateTokens(system) + past.Sum(m => EstimateTokens(m.Content)) + maxChars / 2 > cfg.AiContextTokens * 0.9)
                    {
                        past.RemoveRange(0, 2);
                        WarnContextOnce();
                    }
                    messages.AddRange(past);
                    userLine = msg.Text;
                    messages.Add(new ChatMessage("user", userLine));
                }
                if (EstimateTokens(messages[0].Content) > cfg.AiContextTokens * 0.9) WarnContextOnce();
                return (messages, userLine, history);
            }

            var intime = IsIntime();
            var (messages, userLine, history) = Build(intime);
            // Un message explicite a pu arriver pendant la préparation : on refait la demande en local.
            if (!intime && IsIntime()) { intime = true; (messages, userLine, history) = Build(true); }
            var ai = intime ? _aiIntime! : _calme && _aiCalme is not null ? _aiCalme : _ai!;
            var modeCfg = ModeCfg(intime);
            maxChars = msg.Channel == Channel.Local ? modeCfg.MaxLocalChars : modeCfg.MaxImChars;

            if (msg.Channel == Channel.Im) session.ImTyping(msg.FromId, msg.ImSessionId, true);

            string raw;
            try
            {
                raw = await ai.CompleteAsync(messages, PromptBuilder.MaxTokensFor(maxChars), _ct);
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
                return;
            }

            Send(session, msg, text);
            if (msg.Channel == Channel.Local && who is not null) _memory?.MarkMetInLocal(who.Id);

            // Journal complet de l'échange dans la base, puis résumé court (avec l'IA qui a répondu : locale si intime).
            if (who is not null && _memory is not null)
            {
                _memory.JournaliserMessage(who.Id, _cfg.DisplayName, true, msg.Channel == Channel.Im ? "IM" : "local", text);
                var echange = _memory.JournaliserEchange(who.Id, msg.Channel == Channel.Im ? "IM" : "local", msg.Text, text);
                if (echange is long eid) _ = Task.Run(() => ResumerEchangeAsync(ai, eid, msg.Text, text));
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
                if (nickname is not null) _memory.SetNickname(who.Id, nickname);
                foreach (var n in notes.Take(1)) _memory.AddNote(who.Id, n);
                if (_memory.NeedsCompaction(who.Id)) _ = Task.Run(() => CompactAsync(who.Id));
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
        if (msg.Channel == Channel.Local) _scene.Add(_cfg.DisplayName, text, SummaryAi(), _ct);
    }

    private void NotifyUnavailable(SlSession session, IncomingMessage msg)
    {
        if (_cfg.AiUnavailableMessage.Length == 0 || msg.Channel != Channel.Im) return;
        if (_lastUnavailableNotice.TryGetValue(msg.FromId, out var t) && DateTime.UtcNow - t < TimeSpan.FromMinutes(10)) return;
        _lastUnavailableNotice[msg.FromId] = DateTime.UtcNow;
        session.SendIm(msg.FromId, _cfg.AiUnavailableMessage, msg.ImSessionId);
    }

    /// <summary>Résumé de 3 à 4 lignes d'un échange, écrit dans la base. Sans effet si l'IA ne répond pas.</summary>
    private async Task ResumerEchangeAsync(AiClient ai, long echange, string recu, string repondu)
    {
        try
        {
            var consigne = "Résume cet échange de chat en 3 à 4 lignes courtes, en français, à la troisième personne. " +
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

    private async Task CompactAsync(string id)
    {
        try
        {
            var who = _memory!.Get(id);
            if (who is null || _ai is null) return;
            var reply = await _ai.CompleteAsync(PromptBuilder.BuildCompactionRequest(who, _cfg.MaxNotesPerAvatar), 400, _ct);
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

    public void ClearScene() => _scene.Clear();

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

    public void ClearHistory(UUID id) => _history.TryRemove(id, out _);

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

    /// <summary>Mode intime en cours ? À la fin de la bascule automatique, efface tout ce qui a été dit.</summary>
    public bool IsIntime()
    {
        lock (_modeLock)
        {
            if (!_intimeManual && _intimeAutoUntil != DateTime.MinValue && DateTime.UtcNow >= _intimeAutoUntil)
            {
                _intimeAutoUntil = DateTime.MinValue;
                ForgetIntimate();
                Log.Info("Fin de la bascule automatique : retour au mode normal (scène et historiques effacés).");
            }
            return _intimeManual || _intimeAutoUntil > DateTime.UtcNow;
        }
    }

    /// <summary>Décharge Qwen puis charge Gemma : les deux ensemble débordent de la carte graphique.</summary>
    private async Task PreloadIntimeAsync()
    {
        if (_aiCalme is not null) await _aiCalme.UnloadAsync(_ct);
        await _aiIntime!.CheckAsync(_ct);
    }

    /// <summary>!intime / !normal.</summary>
    public void SetIntime(bool on)
    {
        lock (_modeLock)
        {
            var was = _intimeManual || _intimeAutoUntil > DateTime.UtcNow;
            _intimeManual = on;
            // Charge Gemma tout de suite : la première réponse intime n'attend pas le chargement.
            if (on) { if (!was && _aiIntime is not null) _ = Task.Run(PreloadIntimeAsync); return; }
            _intimeAutoUntil = DateTime.MinValue;
            if (was) ForgetIntimate();
        }
    }

    private void NoteExplicit(string text)
    {
        // En mode calme, pas de bascule automatique : l'intime seulement par !intime.
        if (_aiIntime is null || _calme || !IsExplicit(text)) return;
        lock (_modeLock)
        {
            if (!_intimeManual && _intimeAutoUntil <= DateTime.UtcNow)
            {
                Log.Info("Mots explicites : bascule automatique en mode intime (IA locale).");
                _ = Task.Run(PreloadIntimeAsync);
            }
            _intimeAutoUntil = DateTime.UtcNow.AddMinutes(_cfg.IntimateAutoMinutes);
        }
    }

    private static readonly string[] BdsmTerms =
    {
        "fouet", "fouette", "cravache", "fessee", "fesser", "menottes", "ligotee", "ligote", "baillon",
        "soumise", "soumission", "a genoux", "gode", "vibro", "lingerie", "deshabille", "deshabiller", "lecher",
        "spank", "whip", "bondage", "submissive",
    };

    private bool IsExplicit(string text) =>
        SafetyFilter.ContainsSexualContent(text) ||
        BdsmTerms.Concat(_cfg.IntimateTriggerWords).Any(w => TextTools.MentionsName(text, w));

    /// <summary>Rien de la scène intime ne doit repartir vers l'IA en ligne.</summary>
    private void ForgetIntimate()
    {
        _scene.Clear();
        _history.Clear();
        lock (_recentOpenings) _recentOpenings.Clear();
    }
    public int PendingRequests => Volatile.Read(ref _pending);
}
