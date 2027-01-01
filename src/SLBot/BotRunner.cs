using SLBot.Ai;
using SLBot.Audio;
using SLBot.Config;
using SLBot.Conversation;
using SLBot.Memory;
using SLBot.Sl;
using SLBot.Util;

namespace SLBot;

/// <summary>
/// Boucle de vie d'un bot : connexion, surveillance, reconnexion avec délai croissant,
/// pause, et arrêt propre.
/// </summary>
public sealed class BotRunner
{
    private BotConfig _cfg;
    private AiClient? _ai;
    private AiClient? _aiIntime;
    private AiClient? _aiCalme;
    private readonly MemoryStore? _memory;
    private readonly ConversationManager _conv;
    private readonly KnownPeople? _known;
    private TaskCompletionSource? _pauseSignal;
    private readonly MusicListener? _music;
    private DateTime _configStamp; // dernière modification vue de config.toml / persona.txt / textes du personnage

    public BotRunner(BotConfig cfg)
    {
        _cfg = cfg;
        _ai = cfg.AiEnabled ? new AiClient(cfg) : null;
        // Base partagée (base\slbot.db) : création, imports unique des anciens fichiers, rôle initial.
        BaseBots.Preparer(cfg.Folder);
        _memory = cfg.MemoryEnabled && cfg.AiEnabled ? new MemoryStore(cfg.Folder, cfg.MaxNotesPerAvatar) : null;
        _aiIntime = cfg.IntimateAi is not null ? new AiClient(cfg.IntimateAi) : null;
        _aiCalme = cfg.CalmAi is not null ? new AiClient(cfg.CalmAi) : null;
        _conv = new ConversationManager(cfg, _ai, _aiIntime, _aiCalme, _memory);
        _known = _memory is not null ? new KnownPeople(cfg, _memory) : null;
        // Oreille musicale (VB-CABLE + Whisper local) : tous les bots, sauf les personnages enfants.
        _music = MusicListener.CreateFor(cfg);
        cfg.Music = _music;
        _configStamp = ConfigStamp();
        OwnerCommands.PauseRequested = () =>
        {
            File.WriteAllText(_cfg.PauseFile, "Supprime ce fichier pour relancer la connexion du bot.\n");
            _pauseSignal?.TrySetResult();
            return Task.CompletedTask;
        };
    }

    /// <summary>Renvoie le code de sortie du programme.</summary>
    public async Task<int> RunAsync(CancellationToken ct)
    {
        // En tâche de fond : une IA en ligne surchargée ne doit pas retarder la connexion à SL.
        if (_ai is not null) _ = _ai.CheckAsync(ct);
        if (_aiIntime is not null)
            Log.Info($"Mode intime prêt : IA du menu ({_cfg.IntimateAi!.AiModel}).");
        if (_aiCalme is not null)
            Log.Info($"Mode calme prêt : IA locale {_cfg.CalmAi!.AiModel} (commande !calme).");
        if (_ai is null)
            Log.Info("IA désactivée pour ce bot : il reste connecté sans répondre aux conversations.");

        var attempt = 0;
        var pauseLogged = false;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (File.Exists(_cfg.PauseFile))
                {
                    if (!pauseLogged)
                    {
                        Log.Info($"En pause (fichier {_cfg.PauseFile} présent). Supprime-le pour reconnecter le bot.");
                        pauseLogged = true;
                    }
                    await Task.Delay(TimeSpan.FromSeconds(5), ct);
                    continue;
                }
                pauseLogged = false;

                TimeSpan wait;
                await using (var session = new SlSession(_cfg))
                {
                    var (outcome, message) = await session.LoginAsync(ct);
                    switch (outcome)
                    {
                        case LoginOutcome.Success:
                        {
                            var connectedAt = DateTime.UtcNow;
                            var disconnect = await StayConnectedAsync(session, ct);
                            if (ct.IsCancellationRequested) return 0;
                            if (DateTime.UtcNow - connectedAt > TimeSpan.FromMinutes(10)) attempt = 0;
                            wait = DelayAfterDisconnect(disconnect, ref attempt);
                            break;
                        }

                        case LoginOutcome.WrongCredentials:
                            Log.Error($"Connexion refusée : nom ou mot de passe incorrect. {message}");
                            Log.Error("Le bot s'arrête sans réessayer (trop d'essais pourraient bloquer le compte). " +
                                      "Sur la page des bots, ajoute-le à nouveau avec le même nom et le bon mot de passe.");
                            return 2;

                        case LoginOutcome.MfaRequired:
                            Log.Error("Second Life demande la vérification en deux étapes pour ce compte.");
                            Log.Error("Le bot ne la contourne pas : connecte-toi une fois avec ton viewer pour la faire, " +
                                      "ou désactive la vérification en deux étapes sur ce compte de bot dans ton tableau de bord Second Life.");
                            return 3;

                        case LoginOutcome.UserActionRequired:
                            Log.Error($"Le serveur demande une action de ta part : {message}");
                            Log.Error("Connecte-toi une fois avec ton viewer sur ce compte pour lire et accepter le message " +
                                      "(conditions d'utilisation ou message important), puis relance le bot.");
                            return 4;

                        case LoginOutcome.AlreadyOnline:
                            Log.Warn($"Ce compte semble déjà connecté ailleurs (Livebot, viewer…). {message}");
                            wait = TimeSpan.FromMinutes(5);
                            break;

                        default:
                            attempt++;
                            wait = Backoff(attempt);
                            Log.Warn($"Connexion impossible : {message}");
                            break;
                    }
                }

                if (ct.IsCancellationRequested) break;
                if (File.Exists(_cfg.PauseFile)) continue;
                Log.Info($"Nouvelle tentative de connexion dans {Describe(wait)}.");
                await Task.Delay(wait, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // Ctrl+C
        }
        finally
        {
            _memory?.SaveNow();
            _conv.Arreter();
            _music?.Dispose();
            _ai?.Dispose();
        }
        return 0;
    }

    /// <summary>Reste connecté jusqu'à une coupure, un Ctrl+C ou une pause.</summary>
    private async Task<DisconnectInfo?> StayConnectedAsync(SlSession session, CancellationToken ct)
    {
        var disconnected = new TaskCompletionSource<DisconnectInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Disconnected += info => disconnected.TrySetResult(info);
        _pauseSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _conv.Attach(session, ct);
        // Commandes HUD (détacher / rattacher) écrites par la page de connexion : lues tant que le bot est connecté.
        using var hudCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _ = HudCommandes.RunAsync(session, _cfg.Folder, hudCts.Token);
        // Remet la dernière tenue portée (mémorisée dans la base), après la connexion.
        _ = SLBot.Sl.Inventaire.RestaurerTenueAsync(session, hudCts.Token);
        // Adresse du flux musical de la parcelle (seulement quand l'oreille est allumée).
        using var musicCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (_music is not null) _ = ParcelMusicWatcher.RunAsync(session, _music, musicCts.Token);
        try
        {
            await session.ResolveOwnerAsync(ct);
            if (_known is not null) await _known.ImportIfChangedAsync(session, ct);
            await SLBot.Sl.HauteurVol.AppliquerAsync(session, _cfg, ct);

            var cancelled = Task.Delay(Timeout.Infinite, ct);
            var prochaineAnnonce = DateTime.MinValue;
            while (true)
            {
                var tick = Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None);
                ReloadAiIfChanged();
                // Présence pour le HUD : annonce tout de suite puis toutes les 30 secondes.
                if (DateTime.UtcNow >= prochaineAnnonce)
                {
                    session.AnnoncerPresence();
                    prochaineAnnonce = DateTime.UtcNow.AddSeconds(30);
                }
                var done = await Task.WhenAny(disconnected.Task, _pauseSignal.Task, cancelled, tick);

                if (done == disconnected.Task)
                {
                    var info = await disconnected.Task;
                    Log.Warn($"Déconnecté ({DescribeDisconnect(info.Type)}) : {info.Message}");
                    return info;
                }

                if (done == cancelled || done == _pauseSignal.Task || File.Exists(_cfg.PauseFile))
                {
                    if (done != cancelled && !File.Exists(_cfg.PauseFile))
                        File.WriteAllText(_cfg.PauseFile, "Supprime ce fichier pour relancer la connexion du bot.\n");
                    await session.LogoutAsync();
                    if (done != cancelled) Log.Info("Bot en pause.");
                    return null;
                }
            }
        }
        catch (OperationCanceledException)
        {
            await session.LogoutAsync();
            return null;
        }
        finally
        {
            musicCts.Cancel();
            _music?.SetParcelUrl("");
            _conv.Detach();
        }
    }

    // ------------------------------------------------------------ rechargement de l'IA à chaud

    private static readonly string[] FichiersConfigIa = ["config.toml"]; // les textes sont dans la base

    private DateTime ConfigStamp() => FichiersConfigIa
        .Select(nom => Path.Combine(_cfg.Folder, nom))
        .Append(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_cfg.Folder)) ?? _cfg.Folder, "bots.toml"))
        .Append(SLBot.Memory.BaseBots.Chemin(_cfg.Folder))
        .Append(SLBot.Memory.BaseBots.Chemin(_cfg.Folder) + "-wal")
        .Where(File.Exists)
        .Select(File.GetLastWriteTimeUtc)
        .DefaultIfEmpty(DateTime.MinValue)
        .Max();

    /// <summary>Ce qui change le client IA (fournisseur, adresse, modèle, réglages). Le texte du personnage n'en fait pas partie.</summary>
    private static string AiKey(BotConfig c) =>
        string.Join('|', c.AiProvider, c.AiBaseUrl, c.AiModel, c.AiApiKeyEnvVar, c.AiTemperature, c.AiTimeoutSeconds,
            c.AiDisableThinking, c.AiKeepAliveMinutes, c.AiContextTokens);

    /// <summary>
    /// Relit config.toml, persona.txt et les textes du personnage quand ils changent, puis remplace les clients IA
    /// qui ont changé. La connexion à Second Life n'est pas touchée. Le « active » de [ia] et le mode mineur
    /// ne sont pas rechargés : ça demande un redémarrage.
    /// </summary>
    private void ReloadAiIfChanged()
    {
        var stamp = ConfigStamp();
        if (stamp == _configStamp) return;
        _configStamp = stamp;

        BotConfig fresh;
        try { fresh = BotConfig.Load(_cfg.Folder); }
        catch (Exception ex) when (ex is ConfigException or FormatException or IOException)
        {
            Log.Warn($"Configuration IA non rechargée, on garde celle d'avant : {ex.Message}");
            SLBot.Memory.ApplicationIa.Echec(_cfg.Folder, ex.Message);
            _configStamp = ConfigStamp(); // notre propre écriture ne doit pas relancer un rechargement
            return;
        }

        var merged = _cfg with
        {
            AiEnabled = fresh.AiEnabled,
            AiProvider = fresh.AiProvider,
            AiBaseUrl = fresh.AiBaseUrl,
            AiModel = fresh.AiModel,
            AiApiKeyEnvVar = fresh.AiApiKeyEnvVar,
            AiTemperature = fresh.AiTemperature,
            AiTimeoutSeconds = fresh.AiTimeoutSeconds,
            AiDisableThinking = fresh.AiDisableThinking,
            AiKeepAliveMinutes = fresh.AiKeepAliveMinutes,
            AiContextTokens = fresh.AiContextTokens,
            Persona = fresh.Persona,
            Lore = fresh.Lore,
            StyleExamples = fresh.StyleExamples,
            Reminder = fresh.Reminder,
            IntimateAi = fresh.IntimateAi,
            CalmAi = fresh.CalmAi,
            IntimateAutoMinutes = fresh.IntimateAutoMinutes,
            CallNames = fresh.CallNames,
        };

        var changes = new List<string>();
        var remplaces = new List<AiClient?>();
        if (fresh.AiEnabled != _cfg.AiEnabled)
            changes.Add(fresh.AiEnabled ? "IA activée" : "IA coupée (sans déconnexion)");

        if (merged.AiEnabled)
        {
            // Création ou remplacement du client : aussi quand l'IA vient d'être réactivée (_ai était absent).
            if (_ai is null || AiKey(merged) != AiKey(_cfg))
            {
                Log.Info($"Changement d'IA à chaud : {_cfg.AiProvider} / {_cfg.AiModel} → {merged.AiProvider} / {merged.AiModel} (sans déconnexion).");
                remplaces.Add(_ai);
                _ai = new AiClient(merged);
                _ = _ai.CheckAsync(CancellationToken.None);
                changes.Add($"IA principale → {merged.AiModel} ({merged.AiProvider})");
            }

            var intimeAvant = _cfg.IntimateAi is null ? "" : AiKey(_cfg.IntimateAi);
            var intimeApres = merged.IntimateAi is null ? "" : AiKey(merged.IntimateAi);
            if (intimeAvant != intimeApres)
            {
                remplaces.Add(_aiIntime);
                _aiIntime = merged.IntimateAi is null ? null : new AiClient(merged.IntimateAi);
                changes.Add(merged.IntimateAi is null ? "mode intime retiré" : $"mode intime → {merged.IntimateAi.AiModel}");
            }

            var calmeAvant = _cfg.CalmAi is null ? "" : AiKey(_cfg.CalmAi);
            var calmeApres = merged.CalmAi is null ? "" : AiKey(merged.CalmAi);
            if (calmeAvant != calmeApres)
            {
                remplaces.Add(_aiCalme);
                _aiCalme = merged.CalmAi is null ? null : new AiClient(merged.CalmAi);
                changes.Add(merged.CalmAi is null ? "mode calme retiré" : $"mode calme → {merged.CalmAi.AiModel}");
            }
        }

        if (fresh.Persona != _cfg.Persona || fresh.Lore != _cfg.Lore || fresh.StyleExamples != _cfg.StyleExamples || fresh.Reminder != _cfg.Reminder)
            changes.Add("personnage (persona, contexte, exemples ou rappel)");

        // Accusé : le bot confirme au panneau ce qu'il applique réellement (fournisseur et modèle).
        SLBot.Memory.ApplicationIa.Confirmer(_cfg.Folder,
            merged.AiEnabled ? merged.AiProvider : "IA coupée", merged.AiEnabled ? merged.AiModel : "");
        _configStamp = ConfigStamp(); // notre propre écriture ne doit pas relancer un rechargement (boucle)
        if (changes.Count == 0) return;

        _cfg = merged;
        _conv.ApplyAiConfig(merged, _ai, _aiIntime, _aiCalme);
        foreach (var ancien in remplaces)
            if (ancien is not null) _ = Task.Run(ancien.RetireAsync);

        Log.Info($"Configuration IA rechargée sans reconnexion : {string.Join(" ; ", changes)}.");
    }

    private TimeSpan DelayAfterDisconnect(DisconnectInfo? info, ref int attempt)
    {
        if (info is null) return TimeSpan.FromSeconds(5); // pause : la boucle attendra la suppression du fichier

        if (info.Type == LibreMetaverse.NetworkManager.DisconnectType.ServerInitiated)
        {
            // Souvent : quelqu'un s'est connecté sur ce compte avec un viewer. On ne lui « vole » pas la place.
            Log.Warn("Le serveur a fermé la session. Si tu t'es connecté(e) sur ce compte avec un viewer, c'est normal : " +
                     $"le bot attend {_cfg.WaitAfterKickMinutes} min avant de revenir (ou crée un fichier PAUSE dans son dossier).");
            return TimeSpan.FromMinutes(_cfg.WaitAfterKickMinutes);
        }

        attempt++;
        return Backoff(attempt);
    }

    private TimeSpan Backoff(int attempt)
    {
        var seconds = _cfg.ReconnectInitialSeconds * Math.Pow(2, Math.Max(0, attempt - 1));
        return TimeSpan.FromSeconds(Math.Min(seconds, _cfg.ReconnectMaxMinutes * 60.0));
    }

    private static string Describe(TimeSpan t) =>
        t.TotalMinutes >= 1 ? $"{t.TotalMinutes:0} min" : $"{t.TotalSeconds:0} s";

    private static string DescribeDisconnect(LibreMetaverse.NetworkManager.DisconnectType type) => type switch
    {
        LibreMetaverse.NetworkManager.DisconnectType.ClientInitiated => "à notre demande",
        LibreMetaverse.NetworkManager.DisconnectType.ServerInitiated => "fermée par le serveur",
        LibreMetaverse.NetworkManager.DisconnectType.NetworkTimeout => "le simulateur ne répond plus",
        LibreMetaverse.NetworkManager.DisconnectType.SimShutdown => "la région s'est arrêtée",
        _ => type.ToString(),
    };
}
