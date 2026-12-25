using System.Globalization;
using SLBot.Audio;

namespace SLBot.Config;

/// <summary>
/// Configuration d'un bot, lue depuis son dossier :
///   config.toml       réglages (sans secret)
///   identifiants.toml nom et mot de passe du compte (jamais partagé, exclu de git)
///   persona.txt       caractère du personnage
/// </summary>
public sealed record BotConfig
{
    public required string Folder { get; init; }

    // [bot]
    public required string DisplayName { get; init; }
    public required IReadOnlyList<string> CallNames { get; init; }
    public required string Owner { get; init; }
    public required string StartLocation { get; init; }
    public required bool MinorCharacter { get; init; }

    /// <summary>Oreille musicale de ce bot (null si elle n'est pas créée pour lui).</summary>
    public MusicListener? Music { get; set; }

    // Identifiants (identifiants.toml)
    public required string LoginFirstName { get; init; }
    public required string LoginLastName { get; init; }
    public required string Password { get; init; }

    // [ia]
    public required bool AiEnabled { get; init; }
    public required string AiProvider { get; init; }
    public required string AiBaseUrl { get; init; }
    public required string AiModel { get; init; }
    public required string AiApiKeyEnvVar { get; init; }
    public required double AiTemperature { get; init; }
    public required int AiTimeoutSeconds { get; init; }
    public required bool AiDisableThinking { get; init; }
    public required int AiKeepAliveMinutes { get; init; }
    public required int AiContextTokens { get; init; }

    // [chat]
    public required int MaxLocalChars { get; init; }
    public required int MaxImChars { get; init; }
    public required int HistoryMaxExchanges { get; init; }
    public required double ConversationRadiusMeters { get; init; }
    public required int ConversationWindowSeconds { get; init; }
    public required int MinSecondsBetweenReplies { get; init; }
    public required bool ReplyInIm { get; init; }
    public required bool ReplyImToStrangers { get; init; }
    public required bool ReplyInLocal { get; init; }
    public required bool ToneByRegion { get; init; }
    public required IReadOnlyList<string> IgnoredNames { get; init; }
    public required string AiUnavailableMessage { get; init; }

    // [roleplay]
    public required int SceneLines { get; init; }
    public required int SceneLineMaxChars { get; init; }
    public required bool SceneSummary { get; init; }
    public required int NewSceneAfterMinutes { get; init; }
    public required int SheetsMaxChars { get; init; }

    // [memoire]
    public required bool MemoryEnabled { get; init; }
    public required int MaxNotesPerAvatar { get; init; }

    // [securite]
    public required bool AcceptAnimationsFromAnyone { get; init; }
    public required bool AcceptTeleportFromOwner { get; init; }

    // [reconnexion]
    public required int ReconnectInitialSeconds { get; init; }
    public required int ReconnectMaxMinutes { get; init; }
    public required int WaitAfterKickMinutes { get; init; }

    // [page] : port de la page locale d'inventaire (127.0.0.1). 0 = désactivée.
    public int PagePort { get; init; }

    // [avatar] : hauteur de survol de l'avatar, en mètres (-2.0 à 2.0). 0 = réglage d'origine. Appliquée à la connexion.
    public double HauteurSurvolMetres { get; init; }

    public required string Persona { get; init; }
    /// <summary>contexte.txt (facultatif) : histoire, famille, faits du RP en cours.</summary>
    public required string Lore { get; init; }
    /// <summary>exemples.txt (facultatif) : vraies répliques du personnage, pour le ton.</summary>
    public required string StyleExamples { get; init; }
    /// <summary>rappel.txt (facultatif) : l'essentiel du caractère, répété en toute fin de consigne.</summary>
    public required string Reminder { get; init; }

    // [intime] : « second cerveau » local et privé pour les scènes intimes (null = pas de mode intime)
    public BotConfig? IntimateAi { get; init; }
    // [calme] : IA locale pour le RP tranquille (consigne complète), commande !calme (null = absent)
    public BotConfig? CalmAi { get; init; }
    public int IntimateAutoMinutes { get; init; }
    public IReadOnlyList<string> IntimateTriggerWords { get; init; } = [];

    public string LogFolder => Path.Combine(Folder, "logs");
    public string MemoryFile => Path.Combine(Folder, "memoire", "avatars.json");
    public string PauseFile => Path.Combine(Folder, "PAUSE");

    public static BotConfig Load(string folder)
    {
        folder = Path.GetFullPath(folder);
        if (!Directory.Exists(folder))
            throw new ConfigException($"Le dossier du bot est introuvable : {folder}");

        var configPath = Path.Combine(folder, "config.toml");
        var secretPath = Path.Combine(folder, "identifiants.toml");
        var personaPath = Path.Combine(folder, "persona.txt");

        if (!File.Exists(configPath))
            throw new ConfigException($"Fichier manquant : {configPath}");
        // Identifiants : soit identifiants.toml dans le dossier du bot (ancien mode),
        // soit une section [nom du dossier] dans bots/bots.toml (fichier unique de la page de connexion).
        var c = MiniToml.Parse(File.ReadAllText(configPath), "config.toml");
        var s = File.Exists(secretPath)
            ? MiniToml.Parse(File.ReadAllText(secretPath), "identifiants.toml")
            : ReadCredentialsFromBotsFile(folder);

        var loginName = Str(s, "compte.nom", required: true, file: "identifiants.toml").Trim();
        var password = Str(s, "compte.mot_de_passe", required: true, file: "identifiants.toml");
        if (password.Length == 0 || password.Contains("REMPLACER", StringComparison.OrdinalIgnoreCase))
            throw new ConfigException("identifiants.toml : remplis « mot_de_passe ».");

        if (loginName.Equals("prenom.nom", StringComparison.OrdinalIgnoreCase))
            throw new ConfigException("identifiants.toml : remplace « prenom.nom » par le nom d'utilisateur du bot.");
        var (first, last) = SplitLoginName(loginName);

        // Propriétaire : la valeur du bot (config.toml) l'emporte ; si elle est vide ou non remplie,
        // on prend celle, commune à tous les bots, de bots/bots.toml.
        var owner = Str(c, "bot.proprietaire", "").Trim();
        if (owner.Length == 0 || owner.Contains("REMPLACER", StringComparison.OrdinalIgnoreCase))
        {
            var commun = ProprietaireCommun(folder);
            if (commun.Length > 0) owner = commun;
        }
        if (owner.Contains("REMPLACER", StringComparison.OrdinalIgnoreCase))
            throw new ConfigException("remplis « proprietaire » avec ton nom d'utilisateur SL ou ton UUID : dans bots/bots.toml (pour tous les bots) ou dans config.toml de ce bot.");

        var persona = File.Exists(personaPath) ? File.ReadAllText(personaPath).Trim() : "";
        var lorePath = Path.Combine(folder, "contexte.txt");
        var lore = File.Exists(lorePath) ? File.ReadAllText(lorePath).Trim() : "";
        string ReadOpt(string name) { var path = Path.Combine(folder, name); return File.Exists(path) ? File.ReadAllText(path).Trim() : ""; }
        var aiEnabled = Bool(c, "ia.active", true);
        if (aiEnabled && persona.Length == 0)
            throw new ConfigException($"L'IA est activée mais {personaPath} est vide ou absent.");

        // Choix d'IA commun à tous les bots : bots/bots.toml. Le config du bot n'en contient aucun.
        var (service, modeleCommun) = LireIaGlobale(folder);
        var svc = LireService(folder, service);
        var provider = svc.Fournisseur;
        if (provider is not ("ollama" or "openai"))
            throw new ConfigException($"bots.toml : le service « {service} » doit avoir un fournisseur « ollama » ou « openai ».");

        var displayName = Str(c, "bot.nom_affiche", first);
        var botsToml = LireBotsToml(folder); // [ia] de bots.toml (commun) l'emporte sur le config du bot
        // Noms d'appel et mots du mode intime : ceux du rôle actif (page admin), sinon ceux du config du bot.
        var (rolesNoms, rolesMots) = SLBot.Memory.BaseBots.DeclencheursPour(folder);
        var appels = rolesNoms.Count > 0
            ? rolesNoms.Prepend(displayName).Prepend(first)
            : StrList(c, "bot.surnoms_appel").Concat(StrList(c, "ia.declencheurs_nom")).Prepend(displayName).Prepend(first);

        var cfg = new BotConfig
        {
            Folder = folder,
            DisplayName = displayName,
            CallNames = appels
                .Where(n => n.Trim().Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            Owner = owner,
            StartLocation = Str(c, "bot.lieu_de_depart", "last").Trim(),
            MinorCharacter = Bool(c, "bot.personnage_mineur", false),

            LoginFirstName = first,
            LoginLastName = last,
            Password = password,

            AiEnabled = aiEnabled,
            AiProvider = provider,
            AiBaseUrl = svc.Adresse.TrimEnd('/'),
            AiModel = modeleCommun,
            AiApiKeyEnvVar = svc.CleEnv,
            AiTemperature = IaNum(botsToml, c, "ia.temperature", 0.8),
            AiTimeoutSeconds = (int)IaNum(botsToml, c, "ia.delai_max_secondes", 120),
            AiDisableThinking = IaBool(botsToml, c, "ia.desactiver_reflexion", false),
            AiKeepAliveMinutes = (int)Num(c, "ia.garder_en_memoire_minutes", 10),
            AiContextTokens = Clamp((int)Num(c, "ia.taille_contexte", 8192), 2048, 131072),

            MaxLocalChars = Clamp((int)IaNum(botsToml, c, "chat.longueur_max_local", 300), 50, 3000), // découpée en plusieurs messages SL
            MaxImChars = Clamp((int)IaNum(botsToml, c, "chat.longueur_max_im", 600), 50, 3000),
            HistoryMaxExchanges = Clamp((int)IaNum(botsToml, c, "chat.historique_max_echanges", 10), 0, 50),
            ConversationRadiusMeters = Num(c, "chat.rayon_conversation_metres", 15),
            ConversationWindowSeconds = (int)Num(c, "chat.duree_conversation_secondes", 90),
            MinSecondsBetweenReplies = (int)Num(c, "chat.delai_min_entre_reponses_secondes", 4),
            ReplyInIm = Bool(c, "chat.repondre_en_im", true),
            ReplyImToStrangers = Bool(c, "chat.repondre_im_inconnus", false),
            ReplyInLocal = Bool(c, "chat.repondre_en_local", true),
            ToneByRegion = Bool(c, "chat.ton_selon_region", true),
            IgnoredNames = StrList(c, "chat.ignorer"),
            AiUnavailableMessage = Str(c, "chat.message_ia_absente", ""),

            SceneLines = Clamp((int)Num(c, "roleplay.lignes_scene", 30), 4, 200),
            SceneLineMaxChars = Clamp((int)Num(c, "roleplay.longueur_max_ligne", 800), 100, 2000),
            SceneSummary = Bool(c, "roleplay.resume_scene", true),
            NewSceneAfterMinutes = Clamp((int)Num(c, "roleplay.nouvelle_scene_apres_minutes", 30), 1, 1440),
            SheetsMaxChars = Clamp((int)Num(c, "roleplay.taille_max_fiches", 15000), 1000, 200000),

            MemoryEnabled = Bool(c, "memoire.active", true),
            MaxNotesPerAvatar = Clamp((int)Num(c, "memoire.max_notes_par_avatar", 15), 3, 100),

            AcceptAnimationsFromAnyone = Bool(c, "securite.accepter_animations_de_tous", true),
            AcceptTeleportFromOwner = Bool(c, "securite.accepter_tp_du_proprietaire", true),

            ReconnectInitialSeconds = Clamp((int)Num(c, "reconnexion.delai_initial_secondes", 15), 5, 600),
            ReconnectMaxMinutes = Clamp((int)Num(c, "reconnexion.delai_max_minutes", 15), 1, 240),
            WaitAfterKickMinutes = Clamp((int)Num(c, "reconnexion.attente_apres_expulsion_minutes", 30), 1, 1440),
            PagePort = PortPage((int)Num(c, "page.port", 0)),
            HauteurSurvolMetres = Clamp(Num(c, "avatar.hauteur_survol_m", 0), -2.0, 2.0),

            Persona = persona,
            Lore = lore,
            StyleExamples = ReadOpt("exemples.txt"),
            Reminder = ReadOpt("rappel.txt"),
        };

        if (!aiEnabled) return cfg;
        // Confidentialité : les cerveaux intime et calme tournent sur ce PC, jamais en ligne.
        (string provider, string url) Local(string section)
        {
            var p = Str(c, $"{section}.fournisseur", "ollama").Trim().ToLowerInvariant();
            var a = Str(c, $"{section}.adresse", "http://localhost:11434").TrimEnd('/');
            if (p is not ("ollama" or "openai"))
                throw new ConfigException($"config.toml : [{section}] fournisseur doit valoir \"ollama\" ou \"openai\".");
            if (!Uri.TryCreate(a, UriKind.Absolute, out var u) || !(u.IsLoopback || u.Host == "localhost"))
                throw new ConfigException($"config.toml : [{section}] adresse doit être sur ce PC (http://localhost:…), jamais un service en ligne.");
            return (p, a);
        }

        if (c.ContainsKey("calme.modele"))
        {
            var (calmProvider, calmUrl) = Local("calme");
            cfg = cfg with
            {
                CalmAi = cfg with
                {
                    AiProvider = calmProvider,
                    AiBaseUrl = calmUrl,
                    AiModel = Str(c, "calme.modele", ""),
                    AiApiKeyEnvVar = "",
                    AiTemperature = Num(c, "calme.temperature", cfg.AiTemperature),
                    AiTimeoutSeconds = (int)Num(c, "calme.delai_max_secondes", 90),
                    AiDisableThinking = Bool(c, "calme.desactiver_reflexion", false),
                    AiKeepAliveMinutes = (int)Num(c, "calme.garder_en_memoire_minutes", 10),
                    AiContextTokens = Clamp((int)Num(c, "calme.taille_contexte", 16384), 2048, 131072),
                    MaxLocalChars = Clamp((int)Num(c, "calme.longueur_max", cfg.MaxLocalChars), 50, 3000),
                    MaxImChars = Clamp((int)Num(c, "calme.longueur_max", cfg.MaxImChars), 50, 3000),
                    // rappel_calme.txt (facultatif) : consignes de style ajoutées au rappel, seulement en mode calme.
                    Reminder = (cfg.Reminder + "\n" + ReadOpt("rappel_calme.txt")).Trim(),
                },
            };
        }

        // Mode intime : jamais pour un personnage enfant.
        if (cfg.MinorCharacter || !Bool(c, "intime.active", true)) return cfg;
        // Réglages du mode intime : ceux de bots/bots.toml [intime] l'emportent sur ceux du config du bot.
        var ci = FusionnerCommun(c, folder, "intime");
        var (intProvider, intUrl) = Local("intime");
        return cfg with
        {
            IntimateAi = cfg with
            {
                AiProvider = intProvider,
                AiBaseUrl = intUrl,
                AiModel = Str(ci, "intime.modele", "huihui_ai/gemma-4-abliterated:e2b"),
                AiApiKeyEnvVar = "",
                AiTemperature = Num(ci, "intime.temperature", 0.8),
                AiTimeoutSeconds = (int)Num(ci, "intime.delai_max_secondes", 90),
                AiDisableThinking = Bool(ci, "intime.desactiver_reflexion", true),
                AiKeepAliveMinutes = (int)Num(ci, "intime.garder_en_memoire_minutes", 10),
                AiContextTokens = Clamp((int)Num(ci, "intime.taille_contexte", 10240), 2048, 131072),
                // Consigne allégée : intime.txt (pactes, limites) remplace contexte.txt.
                Lore = ReadOpt("intime.txt"),
                // Réponses et scène plus courtes : Gemma partage la carte graphique avec Firestorm.
                MaxLocalChars = Clamp((int)Num(ci, "intime.longueur_max", 1000), 50, 3000),
                MaxImChars = Clamp((int)Num(ci, "intime.longueur_max", 1000), 50, 3000),
                SceneLines = Clamp((int)Num(ci, "intime.lignes_scene", 20), 4, 200),
            },
            IntimateAutoMinutes = Clamp((int)Num(ci, "intime.duree_minutes", 20), 1, 600),
            IntimateTriggerWords = rolesMots.Count > 0 ? rolesMots : StrList(ci, "intime.mots_declencheurs"),
        };
    }

    /// <summary>
    /// Écrit ia.active = true/false dans config.toml du bot : remplace la valeur,
    /// ou l'ajoute dans [ia] (ou crée [ia]) si elle manque. Renvoie null si c'est fait,
    /// sinon un message d'erreur à montrer.
    /// </summary>
    public static string? EcrireIaActive(string dossierBot, bool actif)
    {
        var fichier = Path.Combine(dossierBot, "config.toml");
        if (!File.Exists(fichier))
            return $"config.toml manquant pour « {Path.GetFileName(dossierBot)} ».";

        var lignes = File.ReadAllLines(fichier).ToList();
        var valeur = actif ? "true" : "false";
        var debut = lignes.FindIndex(l => l.Trim() == "[ia]");
        if (debut < 0)
        {
            lignes.Add("");
            lignes.Add("[ia]");
            lignes.Add($"active = {valeur}");
        }
        else
        {
            var fin = lignes.FindIndex(debut + 1, l => l.TrimStart().StartsWith('['));
            if (fin < 0) fin = lignes.Count;
            var i = lignes.FindIndex(debut + 1, fin - debut - 1, l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^\s*active\s*="));
            if (i >= 0)
                lignes[i] = System.Text.RegularExpressions.Regex.Replace(lignes[i], @"^(\s*active\s*=\s*)\S+", "${1}" + valeur);
            else
                lignes.Insert(debut + 1, $"active = {valeur}");
        }
        File.WriteAllText(fichier, string.Join("\n", lignes) + "\n", new System.Text.UTF8Encoding(false));
        return null;
    }

    /// <summary>
    /// Clé d'API saisie dans bots/bots.toml, section [cles] (gemini = "..." pour GEMINI_API_KEY).
    /// Null si absente. Sert de repli quand la variable d'environnement est vide.
    /// </summary>
    public static string? LireCleLocale(string dossierBot, string nomVariable)
    {
        if (nomVariable.Length == 0) return null;
        try
        {
            var chemin = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dossierBot)) ?? dossierBot, "bots.toml");
            if (!File.Exists(chemin)) return null;
            var nomCle = nomVariable.StartsWith("GEMINI", StringComparison.OrdinalIgnoreCase) ? "gemini" : nomVariable;
            var d = MiniToml.Parse(File.ReadAllText(chemin), "bots.toml");
            var cle = d.TryGetValue($"cles.{nomCle}", out var v) ? Convert.ToString(v)?.Trim() : null;
            return string.IsNullOrEmpty(cle) ? null : cle;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Réglages d'une section (ex. [intime]) : ceux de bots/bots.toml l'emportent sur ceux du config du bot.</summary>
    private static Dictionary<string, object> FusionnerCommun(Dictionary<string, object> c, string folder, string section)
    {
        var fusion = new Dictionary<string, object>(c);
        var chemin = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(folder)) ?? folder, "bots.toml");
        if (!File.Exists(chemin)) return fusion;
        var commun = MiniToml.Parse(File.ReadAllText(chemin), "bots.toml");
        foreach (var (cle, valeur) in commun)
            if (cle.StartsWith(section + ".", StringComparison.Ordinal)) fusion[cle] = valeur;
        return fusion;
    }

    /// <summary>Choix d'IA commun à tous les bots : [ia] dans bots/bots.toml (service et modèle). Valeurs par défaut si absent.</summary>
    /// <summary>bots/bots.toml, lu en entier (vide si absent).</summary>
    public static Dictionary<string, object> LireBotsToml(string dossierBot)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(dossierBot)) ?? dossierBot;
        var chemin = Path.Combine(parent, "bots.toml");
        return File.Exists(chemin) ? MiniToml.Parse(File.ReadAllText(chemin), "bots.toml") : new Dictionary<string, object>();
    }

    /// <summary>Réglage ia.* : pris dans bots.toml [ia] s'il y est, sinon dans le config du bot.</summary>
    private static double IaNum(Dictionary<string, object> commun, Dictionary<string, object> c, string cle, double def) =>
        commun.ContainsKey(cle) ? Num(commun, cle, def) : Num(c, cle, def);

    private static bool IaBool(Dictionary<string, object> commun, Dictionary<string, object> c, string cle, bool def) =>
        commun.ContainsKey(cle) ? Bool(commun, cle, def) : Bool(c, cle, def);

    public static (string Service, string Modele) LireIaGlobale(string dossierBot)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(dossierBot)) ?? dossierBot;
        var chemin = Path.Combine(parent, "bots.toml");
        var service = "gemini";
        var modele = "gemini-3.5-flash-lite";
        if (File.Exists(chemin))
        {
            var d = MiniToml.Parse(File.ReadAllText(chemin), "bots.toml");
            service = Str(d, "ia.service", service, file: "bots.toml").Trim();
            modele = Str(d, "ia.modele", modele, file: "bots.toml").Trim();
        }
        return (service, modele);
    }

    /// <summary>Service d'IA (fournisseur, adresse, variable de clé), tel que défini dans bots/bots.toml.</summary>
    public sealed record ServiceIa(string Fournisseur, string Adresse, string CleEnv);

    /// <summary>Services connus si bots/bots.toml ne définit pas [services.nom] (même valeurs que le fichier d'exemple).</summary>
    private static readonly Dictionary<string, ServiceIa> ServicesParDefaut = new(StringComparer.OrdinalIgnoreCase)
    {
        ["gemini"] = new("openai", "https://generativelanguage.googleapis.com/v1beta/openai", "GEMINI_API_KEY"),
        ["openrouter"] = new("openai", "https://openrouter.ai/api/v1", "OPENROUTER_API_KEY"),
        ["ollama"] = new("ollama", "http://localhost:11434", ""),
    };

    /// <summary>
    /// Lit [services.nom] dans bots/bots.toml (dossier parent du bot). Sans cette section, utilise la valeur par défaut.
    /// </summary>
    public static ServiceIa LireService(string dossierBot, string nom)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(dossierBot)) ?? dossierBot;
        var chemin = Path.Combine(parent, "bots.toml");
        if (File.Exists(chemin))
        {
            var d = MiniToml.Parse(File.ReadAllText(chemin), "bots.toml");
            if (d.ContainsKey($"services.{nom}.fournisseur"))
            {
                return new ServiceIa(
                    Str(d, $"services.{nom}.fournisseur", "ollama", file: "bots.toml").Trim().ToLowerInvariant(),
                    Str(d, $"services.{nom}.adresse", "", file: "bots.toml").Trim(),
                    Str(d, $"services.{nom}.cle_api_variable", "", file: "bots.toml").Trim());
            }
        }
        if (ServicesParDefaut.TryGetValue(nom, out var defaut)) return defaut;
        throw new ConfigException($"Service d'IA « {nom} » introuvable : ajoute [services.{nom}] dans bots/bots.toml.");
    }

    /// <summary>
    /// Lit « proprietaire = "..." » (à la racine, hors section) dans bots/bots.toml,
    /// fichier situé dans le dossier parent de celui du bot. Renvoie "" s'il est absent.
    /// </summary>
    private static string ProprietaireCommun(string folder)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(folder));
        if (parent is null) return "";
        var path = Path.Combine(parent, "bots.toml");
        if (!File.Exists(path)) return "";
        var d = MiniToml.Parse(File.ReadAllText(path), "bots.toml");
        return Str(d, "proprietaire", "", file: "bots.toml").Trim();
    }

    /// <summary>
    /// Lit nom et mot de passe dans bots/bots.toml, section [nom du dossier du bot].
    /// Renvoie les mêmes clés que identifiants.toml (compte.nom, compte.mot_de_passe).
    /// </summary>
    private static Dictionary<string, object> ReadCredentialsFromBotsFile(string folder)
    {
        var botName = Path.GetFileName(folder);
        var parent = Path.GetDirectoryName(folder) ?? folder;
        var path = Path.Combine(parent, "bots.toml");
        if (!File.Exists(path))
            throw new ConfigException(
                $"Identifiants introuvables pour « {botName} » : ajoute le bot avec la page de connexion " +
                $"(ou crée {Path.Combine(folder, "identifiants.toml")}).");

        var all = MiniToml.Parse(File.ReadAllText(path), "bots.toml");
        if (!all.TryGetValue($"{botName}.nom", out var nom) || !all.TryGetValue($"{botName}.mot_de_passe", out var mdp))
            throw new ConfigException($"bots.toml : la section [{botName}] doit contenir « nom » et « mot_de_passe ».");

        return new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            ["compte.nom"] = nom,
            ["compte.mot_de_passe"] = mdp,
        };
    }

    /// <summary>"prenom.nom", "prenom nom" ou "prenom" (= prenom Resident).</summary>
    public static (string first, string last) SplitLoginName(string name)
    {
        var parts = name.Replace('.', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => throw new ConfigException("identifiants.toml : « nom » est vide."),
            1 => (parts[0], "Resident"),
            2 => (parts[0], parts[1]),
            _ => throw new ConfigException("identifiants.toml : « nom » doit être du type \"prenom\" ou \"prenom.nom\"."),
        };
    }

    private static int Clamp(int v, int min, int max) => Math.Min(max, Math.Max(min, v));
    private static double Clamp(double v, double min, double max) => Math.Min(max, Math.Max(min, v));

    private static string Str(Dictionary<string, object> d, string key, string def = "", bool required = false, string file = "config.toml")
    {
        if (d.TryGetValue(key, out var v) && v is not null)
            return Convert.ToString(v, CultureInfo.InvariantCulture) ?? def;
        if (required) throw new ConfigException($"{file} : la clé « {key} » est obligatoire.");
        return def;
    }

    private static bool Bool(Dictionary<string, object> d, string key, bool def)
    {
        if (!d.TryGetValue(key, out var v)) return def;
        return v switch
        {
            bool b => b,
            string s when s.Equals("oui", StringComparison.OrdinalIgnoreCase) => true,
            string s when s.Equals("non", StringComparison.OrdinalIgnoreCase) => false,
            _ => throw new ConfigException($"config.toml : « {key} » doit valoir true ou false."),
        };
    }

    private static int PortPage(int port)
    {
        if (port == 0) return 0;
        if (port < 1024 || port > 65535) throw new ConfigException("config.toml : [page] port doit être entre 1024 et 65535 (ou 0 pour désactiver).");
        return port;
    }

    private static double Num(Dictionary<string, object> d, string key, double def)
    {
        if (!d.TryGetValue(key, out var v)) return def;
        return v switch
        {
            long l => l,
            double x => x,
            _ => throw new ConfigException($"config.toml : « {key} » doit être un nombre."),
        };
    }

    private static List<string> StrList(Dictionary<string, object> d, string key)
    {
        if (!d.TryGetValue(key, out var v)) return new List<string>();
        return v switch
        {
            List<string> l => l,
            string s => new List<string> { s },
            _ => throw new ConfigException($"config.toml : « {key} » doit être une liste, par exemple [\"a\", \"b\"]."),
        };
    }
}

public sealed class ConfigException(string message) : Exception(message);
