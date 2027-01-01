using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace SLBot.Memory;

/// <summary>
/// Source de la configuration : la base quand le coffre est déverrouillé et que la base contient la configuration,
/// sinon les fichiers .toml (filet de sécurité temporaire). Le code existant reçoit toujours du texte TOML :
/// seule la provenance change. Les remarques (repli, coffre fermé) sont gardées ici et journalisées plus tard.
/// </summary>
public static class ConfigSource
{
    private const string MarqueMigration = "config-toml-vers-base-v1";

    private static Coffre? _coffre;
    private static string? _fichierBase;

    private static DateTime? _saisiLe; // moment où le mot de passe maître a été tapé ; null si ouvert par « Ne plus demander sur ce PC »

    /// <summary>Ce qui ouvre le coffre dans cette session (mot de passe, ou clé si ce PC était déverrouillé). Jamais affiché ni journalisé.</summary>
    public static string? SecretSession { get; private set; }

    /// <summary>Première ligne envoyée aux programmes lancés par le panneau. Null si le coffre est fermé.</summary>
    public static string? LigneSession => SecretSession is null ? null : (_saisiLe is null ? PrefixeCle : PrefixeMotDePasse) + SecretSession;

    private const string PrefixeMotDePasse = "motdepasse:", PrefixeCle = "cle:";

    /// <summary>Ouvre le coffre avec la ligne reçue du panneau. Faux si ce n'est pas une telle ligne, ou si elle n'ouvre pas la base.</summary>
    public static bool DeverrouillerAvecLigne(string dossier, string ligne)
    {
        if (ligne.StartsWith(PrefixeMotDePasse, StringComparison.Ordinal)) return Deverrouiller(dossier, ligne[PrefixeMotDePasse.Length..]);
        return ligne.StartsWith(PrefixeCle, StringComparison.Ordinal) && OuvrirAvecCle(dossier, _ => Convert.FromBase64String(ligne[PrefixeCle.Length..]));
    }

    /// <summary>Remarques à journaliser une fois le journal prêt.</summary>
    public static readonly List<string> Remarques = new();

    public static bool Active => _coffre is not null && _fichierBase is not null;

    /// <summary>Déverrouille le coffre. « dossier » : le dossier bots (panneau) ou le dossier d'un bot (processus du bot).</summary>
    public static bool Deverrouiller(string dossier, string motDePasse)
    {
        var fichier = Path.Combine(RacineDe(dossier), "base", "slbot.db");
        // Seul le panneau (dossier bots) peut créer la base. Un bot ne crée jamais une base vide à côté de lui.
        if (!File.Exists(fichier) && !EstDossierBots(dossier))
        {
            Remarque($"Base introuvable ({fichier}) : configuration lue depuis les fichiers .toml.");
            return false;
        }
        try
        {
            using var db = BaseBots.Ouvrir(fichier);
            BaseBots.Structure(db); // installation neuve : crée toutes les tables
            ConfigBase.Structure(db);
            _coffre = Coffre.Deverrouiller(db, motDePasse);
            _fichierBase = fichier;
            CorrigerTypesLocaux(db);
            SecretSession = motDePasse;
            _saisiLe = DateTime.UtcNow;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException or IOException or SqliteException)
        {
            Remarque($"Coffre non déverrouillé ({ex.Message}) : configuration lue depuis les fichiers .toml.");
            return false;
        }
    }

    /// <summary>Ouvre le coffre d'une base existante avec sa clé. « trouver » reçoit le sel du coffre et rend la clé, ou null.</summary>
    private static bool OuvrirAvecCle(string dossier, Func<byte[], byte[]?> trouver)
    {
        var fichier = Path.Combine(RacineDe(dossier), "base", "slbot.db");
        if (!File.Exists(fichier)) return false;
        try
        {
            using var db = BaseBots.Ouvrir(fichier);
            BaseBots.Structure(db);
            ConfigBase.Structure(db);
            if (Coffre.Sel(db) is not { } sel || trouver(sel) is not { } cle || Coffre.OuvrirAvecCle(db, cle) is not { } coffre) return false;
            _coffre = coffre;
            _fichierBase = fichier;
            CorrigerTypesLocaux(db);
            SecretSession = Convert.ToBase64String(cle);
            _saisiLe = null;
            return true;
        }
        catch (Exception ex) when (ex is FormatException or UnauthorizedAccessException or IOException or SqliteException)
        {
            Remarque($"Coffre non déverrouillé ({ex.Message}).");
            return false;
        }
    }

    // ---------- « Ne plus demander sur ce PC » ----------

    /// <summary>État pour la page admin : option choisie, date de fin, et si elle peut être activée maintenant (mot de passe tapé dans cette session).</summary>
    public static (bool Actif, DateTime? Expire, bool Activable) EtatPC()
    {
        if (!Active) return (false, null, false);
        using var db = Ouvrir();
        var etat = Coffre.Sel(db) is { } sel ? DeverrouillagePC.Lire(sel, DateTime.UtcNow) : null;
        return (etat?.Cle is not null, etat?.Expire, DeverrouillagePC.Disponible && _saisiLe is { } s && s.AddDays(DeverrouillagePC.Jours) > DateTime.UtcNow);
    }

    /// <summary>Garde le déverrouillage sur ce PC. Refusé si le mot de passe maître n'a pas été tapé dans cette session.</summary>
    public static bool GarderSurCePC()
    {
        if (!EtatPC().Activable) return false;
        using var db = Ouvrir();
        DeverrouillagePC.Enregistrer(Coffre.Sel(db)!, _coffre!.Cle, _saisiLe!.Value);
        return true;
    }

    /// <summary>Efface le déverrouillage gardé sur ce PC pour cette base, même si le coffre est fermé.</summary>
    public static void OublierCePC(SqliteConnection db)
    {
        if (Coffre.Sel(db) is { } sel) DeverrouillagePC.Oublier(sel);
    }

    /// <summary>Racine du projet, où se trouve base\slbot.db. « dossier » : le dossier bots, ou le dossier d'un bot.</summary>
    public static string RacineDe(string dossier)
    {
        var plein = Path.GetFullPath(dossier).TrimEnd('\\', '/');
        if (EstDossierBots(plein)) return Path.GetDirectoryName(plein) ?? plein;
        var parent = Path.GetDirectoryName(plein) ?? plein;
        if (EstDossierBots(parent)) return Path.GetDirectoryName(parent) ?? parent;
        return Path.GetFullPath(Path.Combine(plein, "..", ".."));
    }

    private static bool EstDossierBots(string dossier) =>
        Path.GetFileName(dossier.TrimEnd('\\', '/')).Equals("bots", StringComparison.OrdinalIgnoreCase);

    /// <summary>Demande le mot de passe maître jusqu'à 3 fois (saisie masquée). Vide = passer.</summary>
    public static bool DemanderEtDeverrouiller(string dossier, string invite)
    {
        var (choisi, expire) = (false, (DateTime?)null);
        if (OuvrirAvecCle(dossier, sel =>
            {
                var etat = DeverrouillagePC.Lire(sel, DateTime.UtcNow);
                (choisi, expire) = (etat.Existe, etat.Expire);
                return etat.Cle;
            }))
        {
            Console.WriteLine($"Base déverrouillée par ton compte Windows sur ce PC, jusqu'au {expire!.Value.ToLocalTime():dd/MM/yyyy}.");
            return true;
        }
        if (choisi) Console.WriteLine($"Les {DeverrouillagePC.Jours} jours sont passés : tape ton mot de passe maître une fois.");
        for (var essai = 1; essai <= 3; essai++)
        {
            var motDePasse = ConfigBase.DemanderMotDePasse(invite);
            if (motDePasse.Length == 0) return false;
            if (Deverrouiller(dossier, motDePasse))
            {
                try { if (choisi) GarderSurCePC(); } // option déjà choisie : repart pour 30 jours
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
                { Console.WriteLine($"« Ne plus demander sur ce PC » n'a pas pu être renouvelé : {ex.Message}"); }
                return true;
            }
            Console.WriteLine($"Mot de passe incorrect, ou base illisible (essai {essai} sur 3). Détail dans le journal.");
        }
        return false;
    }

    /// <summary>
    /// Corrige le type des IA locales : un fournisseur dont l'adresse est sur ce PC (localhost, 127.0.0.1)
    /// est une IA locale. Idempotent, ne touche jamais à une IA déjà locale ni à une adresse distante.
    /// </summary>
    private static void CorrigerTypesLocaux(SqliteConnection db)
    {
        using var c = BaseBots.Cmd(db,
            "UPDATE fournisseurs_ia SET type = 'local', maj = @m WHERE type <> 'local' AND (adresse LIKE 'http://localhost%' OR adresse LIKE 'http://127.0.0.1%')",
            ("@m", Maintenant()));
        var n = c.ExecuteNonQuery();
        if (n > 0) Remarque($"{n} fournisseur(s) corrigé(s) : type « IA locale » (adresse sur ce PC).");
    }

    /// <summary>Texte TOML d'un fichier de config : depuis la base si elle est prête et non vide, sinon le fichier.</summary>
    public static string Texte(string chemin)
    {
        var nom = Path.GetFileName(chemin);
        try
        {
            var depuisBase = Generer(nom, chemin);
            if (depuisBase is not null) return depuisBase;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or FormatException or ArgumentException or InvalidOperationException)
        {
            Remarque($"Base illisible pour {nom} ({ex.Message}) : repli sur le fichier .toml.");
        }
        Remarque($"{nom} : lu depuis le fichier de secours (base non prête ou vide).");
        return File.Exists(chemin) ? File.ReadAllText(chemin) : "";
    }

    /// <summary>Range la configuration des fichiers dans la base, une seule fois. Le rapport ne contient aucune valeur.</summary>
    public static ConfigBase.Rapport? MigrerUneFois(string dossierBots)
    {
        if (!Active) return null;
        using var db = Ouvrir();
        using (var deja = BaseBots.Cmd(db, "SELECT COUNT(*) FROM migrations WHERE cle = @c", ("@c", MarqueMigration)))
        {
            if ((long)deja.ExecuteScalar()! > 0) return null;
        }
        var rapport = ConfigBase.Migrer(db, _coffre!, dossierBots);
        using (var marque = BaseBots.Cmd(db, "INSERT OR REPLACE INTO migrations(cle, fait_le) VALUES(@c, @d)", ("@c", MarqueMigration), ("@d", Maintenant())))
            marque.ExecuteNonQuery();
        return rapport;
    }

    /// <summary>
    /// Reprend dans la base le propriétaire, son nom et les clés d'IA écrits dans bots.toml, au lancement du panneau.
    /// Une ligne vide ne change rien, et une ligne déjà reprise n'écrase pas une valeur changée depuis dans l'administration. Renvoie les noms repris, jamais les valeurs.
    /// </summary>
    public static List<string> ReprendreFichier(string dossierBots)
    {
        var repris = new List<string>();
        var chemin = Path.Combine(dossierBots, "bots.toml");
        if (!Active || !File.Exists(chemin)) return repris;
        foreach (var (cle, valeur) in SLBot.Config.MiniToml.Parse(File.ReadAllText(chemin), "bots.toml"))
        {
            var texte = valeur?.ToString()?.Trim() ?? "";
            if (texte.Length == 0) continue;
            // Empreinte de la dernière valeur reprise : on n'agit que si la ligne du fichier a changé.
            var empreinte = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(texte)));
            if (Empreinte(cle) == empreinte) continue;
            if (cle is "proprietaire" or "proprietaire_nom_affiche" or "proprietaire_nom_a_eviter") EcrireReglage("commun", cle, Json(texte));
            else if (cle.StartsWith("cles.", StringComparison.Ordinal))
            {
                using var db = Ouvrir();
                using var s = BaseBots.Cmd(db,
                    "INSERT INTO secrets (nom, valeur_chiffree, maj) VALUES (@n, @v, @m) ON CONFLICT(nom) DO UPDATE SET valeur_chiffree = excluded.valeur_chiffree, maj = excluded.maj",
                    ("@n", "cle:" + cle[5..]), ("@v", _coffre!.Chiffrer(texte)), ("@m", Maintenant()));
                s.ExecuteNonQuery();
            }
            else continue;
            NoterEmpreinte(cle, empreinte);
            repris.Add(cle);
        }
        return repris;
    }

    private static string? Empreinte(string cle)
    {
        using var db = Ouvrir();
        using var c = BaseBots.Cmd(db, "SELECT fait_le FROM migrations WHERE cle = @c", ("@c", "bots.toml:" + cle));
        return c.ExecuteScalar() as string;
    }

    private static void NoterEmpreinte(string cle, string empreinte)
    {
        using var db = Ouvrir();
        using var c = BaseBots.Cmd(db, "INSERT OR REPLACE INTO migrations(cle, fait_le) VALUES(@c, @e)", ("@c", "bots.toml:" + cle), ("@e", empreinte));
        c.ExecuteNonQuery();
    }

    /// <summary>Secret déchiffré (clé IA) pour un test de connexion. Null si absent ou coffre fermé.</summary>
    public static string? LireSecret(string nom)
    {
        if (!Active) return null;
        using var db = Ouvrir();
        using var c = BaseBots.Cmd(db, "SELECT valeur_chiffree FROM secrets WHERE nom = @n", ("@n", nom));
        return c.ExecuteScalar() is string chiffre ? Dechiffrer(chiffre) : null;
    }

    /// <summary>Réglage (commun, intime ou nom d'un bot) : valeur déjà au format JSON.</summary>
    public static void EcrireReglage(string portee, string cle, string valeurJson)
    {
        using var db = Ouvrir();
        using var c = BaseBots.Cmd(db,
            "INSERT INTO reglages (portee, cle, valeur) VALUES (@p, @c, @v) ON CONFLICT(portee, cle) DO UPDATE SET valeur = excluded.valeur",
            ("@p", portee), ("@c", cle), ("@v", valeurJson));
        c.ExecuteNonQuery();
    }

    /// <summary>Réglages par défaut d'un nouveau bot : n'écrase jamais une valeur déjà présente.</summary>
    public static void EcrireDefauts(string bot, IEnumerable<KeyValuePair<string, object>> valeurs)
    {
        using var db = Ouvrir();
        foreach (var (cle, valeur) in valeurs)
        {
            using var c = BaseBots.Cmd(db,
                "INSERT OR IGNORE INTO reglages (portee, cle, valeur) VALUES (@p, @c, @v)",
                ("@p", bot), ("@c", cle), ("@v", JsonSerializer.Serialize(valeur)));
            c.ExecuteNonQuery();
        }
    }

    /// <summary>Compte SL d'un bot et son mot de passe (chiffré dans la base).</summary>
    public static void EcrireCompte(string bot, string compte, string motDePasse)
    {
        if (_coffre is null) throw new InvalidOperationException("Coffre non déverrouillé.");
        using var db = Ouvrir();
        using (var c = BaseBots.Cmd(db,
            "INSERT INTO comptes_bots (bot, compte, maj) VALUES (@b, @c, @m) ON CONFLICT(bot) DO UPDATE SET compte = excluded.compte, maj = excluded.maj",
            ("@b", bot), ("@c", compte), ("@m", Maintenant())))
            c.ExecuteNonQuery();
        using var s = BaseBots.Cmd(db,
            "INSERT INTO secrets (nom, valeur_chiffree, maj) VALUES (@n, @v, @m) ON CONFLICT(nom) DO UPDATE SET valeur_chiffree = excluded.valeur_chiffree, maj = excluded.maj",
            ("@n", "mdp:" + bot), ("@v", _coffre.Chiffrer(motDePasse)), ("@m", Maintenant()));
        s.ExecuteNonQuery();
    }

    /// <summary>Fournisseur d'IA (le service de bots.toml), sans toucher à un modèle déjà saisi dans l'administration.</summary>
    public static void EcrireFournisseur(string nom, string fournisseur, string adresse, string cleEnv, string modele)
    {
        using var db = Ouvrir();
        using var c = BaseBots.Cmd(db,
            "INSERT INTO fournisseurs_ia (nom, type, adresse, modele, variable_cle, maj) VALUES (@n, @t, @a, @m, @v, @d) " +
            "ON CONFLICT(nom) DO UPDATE SET type = excluded.type, adresse = excluded.adresse, variable_cle = excluded.variable_cle, maj = excluded.maj",
            ("@n", nom), ("@t", fournisseur == "ollama" ? "local" : "distant"), ("@a", adresse),
            ("@m", modele), ("@v", cleEnv), ("@d", Maintenant()));
        c.ExecuteNonQuery();
    }

    // ---------- génération du texte TOML depuis la base ----------

    private static string? Generer(string nom, string chemin)
    {
        if (!Active || !File.Exists(_fichierBase!)) return null;
        using var db = BaseBots.Ouvrir(_fichierBase!);
        ConfigBase.Structure(db);
        if (nom.Equals("bots.toml", StringComparison.OrdinalIgnoreCase)) return GenererBots(db);
        if (nom.Equals("config.toml", StringComparison.OrdinalIgnoreCase))
            return GenererBot(db, BaseBots.NomBot(Path.GetDirectoryName(Path.GetFullPath(chemin)) ?? ""));
        return null;
    }

    private static string? GenererBots(SqliteConnection db)
    {
        var comptes = Lire(db, "SELECT bot, compte FROM comptes_bots ORDER BY bot");
        var fournisseurs = Lire(db, "SELECT nom, type, adresse, variable_cle FROM fournisseurs_ia ORDER BY nom");
        var communs = Lire(db, "SELECT cle, valeur FROM reglages WHERE portee = 'commun' ORDER BY cle");
        if (comptes.Count == 0 && fournisseurs.Count == 0 && communs.Count == 0) return null;

        var lignes = new List<(string Cle, string Valeur)>();
        foreach (var r in communs) lignes.Add(((string)r[0], (string)r[1]));
        foreach (var r in Lire(db, "SELECT cle, valeur FROM reglages WHERE portee = 'intime' ORDER BY cle"))
            lignes.Add(("intime." + (string)r[0], (string)r[1]));
        foreach (var r in Lire(db, "SELECT nom, valeur_chiffree FROM secrets WHERE nom LIKE 'cle:%' ORDER BY nom"))
            lignes.Add(("cles." + ((string)r[0])[4..], Json(Dechiffrer((string)r[1]))));
        foreach (var r in comptes)
        {
            var bot = (string)r[0];
            lignes.Add((bot + ".nom", Json((string)r[1])));
            foreach (var m in Lire(db, "SELECT valeur_chiffree FROM secrets WHERE nom = @n", ("@n", "mdp:" + bot)))
                lignes.Add((bot + ".mot_de_passe", Json(Dechiffrer((string)m[0]))));
        }
        foreach (var r in fournisseurs)
        {
            var section = "services." + (string)r[0];
            lignes.Add((section + ".fournisseur", Json((string)r[1] == "local" ? "ollama" : "openai")));
            lignes.Add((section + ".adresse", Json((string)r[2])));
            if (((string)r[3]).Length > 0) lignes.Add((section + ".cle_api_variable", Json((string)r[3])));
        }
        var sb = new StringBuilder();
        EcrireGroupe(sb, lignes);
        return sb.ToString();
    }

    private static string? GenererBot(SqliteConnection db, string bot)
    {
        var lignes = Lire(db, "SELECT cle, valeur FROM reglages WHERE portee = @p ORDER BY cle", ("@p", bot))
            .Select(r => ((string)r[0], (string)r[1])).ToList();
        if (lignes.Count == 0) return null;
        var sb = new StringBuilder();
        EcrireGroupe(sb, lignes);
        return sb.ToString();
    }

    /// <summary>Écrit les clés sans section d'abord, puis une section [x] par préfixe « x.cle ».</summary>
    private static void EcrireGroupe(StringBuilder sb, IEnumerable<(string Cle, string Valeur)> lignes)
    {
        var groupes = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (cle, valeur) in lignes)
        {
            var p = cle.LastIndexOf('.');
            var section = p < 0 ? "" : cle[..p];
            var sousCle = p < 0 ? cle : cle[(p + 1)..];
            if (!groupes.TryGetValue(section, out var liste))
            {
                liste = new List<string>();
                groupes[section] = liste;
            }
            liste.Add($"{sousCle} = {valeur}");
        }
        if (groupes.TryGetValue("", out var racine))
            foreach (var l in racine) sb.AppendLine(l);
        foreach (var (section, liste) in groupes)
        {
            if (section.Length == 0) continue;
            sb.AppendLine();
            sb.AppendLine($"[{section}]");
            foreach (var l in liste) sb.AppendLine(l);
        }
    }

    // ---------- outils ----------

    private static SqliteConnection Ouvrir()
    {
        if (!Active) throw new InvalidOperationException("Coffre non déverrouillé.");
        var db = BaseBots.Ouvrir(_fichierBase!);
        ConfigBase.Structure(db);
        return db;
    }

    private static List<object[]> Lire(SqliteConnection db, string sql, params (string nom, object? valeur)[] parametres)
    {
        var resultat = new List<object[]>();
        using var c = BaseBots.Cmd(db, sql, parametres);
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            var ligne = new object[r.FieldCount];
            r.GetValues(ligne);
            resultat.Add(ligne);
        }
        return resultat;
    }

    private static string Json(string texte) => JsonSerializer.Serialize(texte);

    private static string Dechiffrer(string texteChiffre) => _coffre!.Dechiffrer(texteChiffre);

    private static string Maintenant() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

    private static void Remarque(string message)
    {
        if (!Remarques.Contains(message)) Remarques.Add(message);
    }
}
