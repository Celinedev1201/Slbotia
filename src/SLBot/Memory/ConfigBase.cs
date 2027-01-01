using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SLBot.Config;

namespace SLBot.Memory;

/// <summary>
/// Configuration dans la base : fournisseurs d'IA (locaux et distants), réglages communs,
/// réglages par bot, comptes des bots, et secrets chiffrés (clés IA, mots de passe).
/// Migration depuis bots.toml et config.toml : une seule fois, idempotente. Elle n'écrase jamais
/// une valeur déjà présente en base, et ne supprime aucun fichier.
/// </summary>
public static class ConfigBase
{
    public const string Schema = """
CREATE TABLE IF NOT EXISTS fournisseurs_ia (
    nom                  TEXT PRIMARY KEY,
    type                 TEXT NOT NULL DEFAULT 'distant',   -- 'distant' (API) ou 'local' (serveur sur ce PC)
    adresse              TEXT NOT NULL DEFAULT '',
    modele               TEXT NOT NULL DEFAULT '',
    variable_cle         TEXT NOT NULL DEFAULT '',          -- nom de la clé dans secrets (cle:<nom>)
    temperature          REAL NOT NULL DEFAULT 0.8,
    longueur_max         INTEGER NOT NULL DEFAULT 600,
    reflexion_desactivee INTEGER NOT NULL DEFAULT 0,
    parametres           TEXT NOT NULL DEFAULT '{}',        -- autres réglages, en JSON
    maj                  TEXT NOT NULL DEFAULT ''
);
CREATE TABLE IF NOT EXISTS reglages (
    portee  TEXT NOT NULL,      -- 'commun', 'intime', ou le nom du bot
    cle     TEXT NOT NULL,      -- ex. 'ia.service', 'chat.longueur_max_im', 'bot.nom_affiche'
    valeur  TEXT NOT NULL,      -- JSON
    PRIMARY KEY (portee, cle)
);
CREATE TABLE IF NOT EXISTS comptes_bots (
    bot     TEXT PRIMARY KEY,   -- nom du dossier bots\<nom>
    compte  TEXT NOT NULL,      -- prénom.nom du compte SL (non secret)
    maj     TEXT NOT NULL DEFAULT ''
);
CREATE TABLE IF NOT EXISTS secrets (
    nom              TEXT PRIMARY KEY,   -- 'cle:<nom>' pour une clé IA, 'mdp:<bot>' pour un mot de passe
    valeur_chiffree  TEXT NOT NULL,      -- chiffré par le Coffre
    maj              TEXT NOT NULL DEFAULT ''
);
""";

    /// <summary>Journal des sauvegardes de la base (date, fichier, taille, résumé). Aucune clé n'y figure.</summary>
    public const string SchemaJournal = """
CREATE TABLE IF NOT EXISTS sauvegardes (
    id       INTEGER PRIMARY KEY,
    fait_le  TEXT NOT NULL,
    chemin   TEXT NOT NULL,
    taille   INTEGER NOT NULL DEFAULT 0,
    resume   TEXT NOT NULL DEFAULT ''
);
""";

    private static void AjouterColonnesSauvegardes(SqliteConnection db)
    {
        foreach (var (nom, definition) in new[]
                 {
                     ("reussie", "INTEGER NOT NULL DEFAULT 1"),
                     ("type", "TEXT NOT NULL DEFAULT 'manuelle'"),
                     ("supprimee", "INTEGER NOT NULL DEFAULT 0"),
                 })
        {
            using var verifier = BaseBots.Cmd(db, "SELECT COUNT(*) FROM pragma_table_info('sauvegardes') WHERE name = @n", ("@n", nom));
            if ((long)verifier.ExecuteScalar()! == 0)
                BaseBots.Executer(db, $"ALTER TABLE sauvegardes ADD COLUMN {nom} {definition}");
        }
    }

    /// <summary>Rapport de migration : nombre d'éléments par catégorie (jamais de valeur).</summary>
    public sealed class Rapport
    {
        public readonly SortedDictionary<string, int> Compte = new();
        public void Ajoute(string categorie, bool nouveau)
        {
            Compte.TryGetValue(categorie, out var n);
            Compte[categorie] = n + (nouveau ? 1 : 0);
        }
    }

    /// <summary>Crée les tables de configuration (sans toucher aux autres tables).</summary>
    public static void Structure(SqliteConnection db)
    {
        using var c = db.CreateCommand();
        c.CommandText = Schema + Coffre.Schema + SchemaJournal;
        c.ExecuteNonQuery();
        AjouterColonnesSauvegardes(db);
    }

    /// <summary>
    /// Importe bots.toml, bots/&lt;bot&gt;/config.toml dans la base. Idempotent : INSERT OR IGNORE,
    /// donc une valeur déjà modifiée dans l'administration n'est jamais écrasée.
    /// </summary>
    public static Rapport Migrer(SqliteConnection db, Coffre coffre, string dossierBots)
    {
        var rapport = new Rapport();
        var maintenant = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        using var tx = db.BeginTransaction();

        var cheminBots = Path.Combine(dossierBots, "bots.toml");
        if (File.Exists(cheminBots))
        {
            var d = MiniToml.Parse(File.ReadAllText(cheminBots), "bots.toml");
            foreach (var (section, cle, valeur) in Eclater(d))
            {
                switch (section)
                {
                    case "":
                        Reglage(db, "commun", cle, valeur, rapport, "commun");
                        break;
                    case "cles":
                        Secret(db, coffre, "cle:" + cle, valeur, maintenant, rapport, "clés IA");
                        break;
                    case "ia" or "chat":
                        Reglage(db, "commun", section + "." + cle, valeur, rapport, "réglages communs");
                        break;
                    case "intime":
                        Reglage(db, "intime", cle, valeur, rapport, "réglages intime");
                        break;
                    default:
                        if (section.StartsWith("services.", StringComparison.OrdinalIgnoreCase))
                        {
                            Fournisseur(db, section["services.".Length..], cle, valeur, maintenant, rapport);
                        }
                        else if (cle == "mot_de_passe")
                        {
                            Secret(db, coffre, "mdp:" + section, valeur, maintenant, rapport, "mots de passe");
                        }
                        else if (cle == "nom")
                        {
                            Compte(db, section, valeur?.ToString() ?? "", maintenant, rapport);
                        }
                        break;
                }
            }
        }

        // Modèle propre au fournisseur choisi dans [ia] : on le range sur ce fournisseur (jamais écrasé).
        if (File.Exists(cheminBots))
        {
            var d0 = MiniToml.Parse(File.ReadAllText(cheminBots), "bots.toml");
            if (d0.TryGetValue("ia.service", out var svc) && d0.TryGetValue("ia.modele", out var mod))
            {
                using var c = db.CreateCommand();
                c.CommandText = "UPDATE fournisseurs_ia SET modele = @m WHERE nom = @n AND modele = ''";
                c.Parameters.AddWithValue("@m", mod?.ToString() ?? "");
                c.Parameters.AddWithValue("@n", svc?.ToString() ?? "");
                rapport.Ajoute("modèles des fournisseurs", c.ExecuteNonQuery() == 1);
            }
        }

        var dossiers = Directory.Exists(dossierBots) ? Directory.GetDirectories(dossierBots) : [];
        foreach (var dossier in dossiers)
        {
            var nomBot = Path.GetFileName(dossier);
            var config = Path.Combine(dossier, "config.toml");
            if (!File.Exists(config)) continue;
            var d = MiniToml.Parse(File.ReadAllText(config), "config.toml");
            foreach (var (section, cle, valeur) in Eclater(d))
                Reglage(db, nomBot, (section.Length > 0 ? section + "." : "") + cle, valeur, rapport, "réglages des bots");
        }

        tx.Commit();
        return rapport;
    }

    /// <summary>Point d'entrée « SLBot.exe --migrer-config » : demande le mot de passe maître, migre, ne lance aucun bot.</summary>
    public static int LancerMigration(string racine)
    {
        var fichier = BaseBots.Chemin(Path.Combine(racine, "bots", "_"));
        Console.Write("Mot de passe maître (saisie masquée) : ");
        var motDePasse = LireMasque();
        try
        {
            using var db = BaseBots.Ouvrir(fichier);
            Structure(db);
            var coffre = Coffre.Deverrouiller(db, motDePasse);
            var rapport = Migrer(db, coffre, Path.Combine(racine, "bots"));
            Console.WriteLine("Migration terminée. Nombre d'éléments par catégorie (aucune valeur affichée) :");
            foreach (var (categorie, n) in rapport.Compte)
                Console.WriteLine($"  {categorie} : {n} nouveau(x)");
            return 0;
        }
        catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException or IOException)
        {
            Console.WriteLine($"Migration non faite : {ex.Message}");
            return 1;
        }
    }

    /// <summary>
    /// Nom, dans secrets, de la clé d'un fournisseur. Même règle que BotConfig.LireCleLocale :
    /// une variable GEMINI_* est rangée sous « gemini » ; les autres gardent leur nom de variable.
    /// Ex. GEMINI_API_KEY → cle:gemini ; OPENROUTER_API_KEY → cle:OPENROUTER_API_KEY.
    /// </summary>
    public static string NomSecretCle(string variable) =>
        "cle:" + (variable.StartsWith("GEMINI", StringComparison.OrdinalIgnoreCase) ? "gemini" : variable);

    // ---------- outils internes ----------

    private static void Reglage(SqliteConnection db, string portee, string cle, object? valeur, Rapport r, string categorie)
    {
        using var c = db.CreateCommand();
        c.CommandText = "INSERT OR IGNORE INTO reglages (portee, cle, valeur) VALUES (@p, @c, @v)";
        c.Parameters.AddWithValue("@p", portee);
        c.Parameters.AddWithValue("@c", cle);
        c.Parameters.AddWithValue("@v", JsonSerializer.Serialize(valeur));
        r.Ajoute(categorie, c.ExecuteNonQuery() == 1);
    }

    private static void Secret(SqliteConnection db, Coffre coffre, string nom, object? valeur, string maj, Rapport r, string categorie)
    {
        var clair = valeur?.ToString() ?? "";
        if (clair.Length == 0) return; // rien à protéger : valeur vide non importée
        using var c = db.CreateCommand();
        c.CommandText = "INSERT OR IGNORE INTO secrets (nom, valeur_chiffree, maj) VALUES (@n, @v, @m)";
        c.Parameters.AddWithValue("@n", nom);
        c.Parameters.AddWithValue("@v", coffre.Chiffrer(clair));
        c.Parameters.AddWithValue("@m", maj);
        r.Ajoute(categorie, c.ExecuteNonQuery() == 1);
    }

    private static void Compte(SqliteConnection db, string bot, string compte, string maj, Rapport r)
    {
        using var c = db.CreateCommand();
        c.CommandText = "INSERT OR IGNORE INTO comptes_bots (bot, compte, maj) VALUES (@b, @c, @m)";
        c.Parameters.AddWithValue("@b", bot);
        c.Parameters.AddWithValue("@c", compte);
        c.Parameters.AddWithValue("@m", maj);
        r.Ajoute("comptes SL", c.ExecuteNonQuery() == 1);
    }

    private static void Fournisseur(SqliteConnection db, string nom, string cle, object? valeur, string maj, Rapport r)
    {
        var texte = valeur?.ToString() ?? "";
        // Une ligne par fournisseur : on la crée si besoin, puis on remplit le champ lu.
        using (var creer = db.CreateCommand())
        {
            creer.CommandText = "INSERT OR IGNORE INTO fournisseurs_ia (nom, maj) VALUES (@n, @m)";
            creer.Parameters.AddWithValue("@n", nom);
            creer.Parameters.AddWithValue("@m", maj);
            creer.ExecuteNonQuery();
        }
        var colonne = cle switch
        {
            "fournisseur" => "type",
            "adresse" => "adresse",
            "cle_api_variable" => "variable_cle",
            _ => null,
        };
        if (colonne is null) return;
        if (colonne == "type")
            texte = texte.Equals("ollama", StringComparison.OrdinalIgnoreCase) ? "local" : "distant";
        using var c = db.CreateCommand();
        // Ne remplit que si la valeur est encore vide : une modification faite dans l'administration reste.
        c.CommandText = colonne == "type"
            ? "UPDATE fournisseurs_ia SET type = 'local', maj = @m WHERE nom = @n AND type <> 'local' AND @v = 'local'"
            : $"UPDATE fournisseurs_ia SET {colonne} = @v, maj = @m WHERE nom = @n AND {colonne} = ''";
        c.Parameters.AddWithValue("@v", texte);
        c.Parameters.AddWithValue("@m", maj);
        c.Parameters.AddWithValue("@n", nom);
        r.Ajoute("fournisseurs d'IA", c.ExecuteNonQuery() == 1);
    }

    /// <summary>Découpe « section.cle » en (section, cle, valeur). Une clé sans point va dans la section vide.</summary>
    private static IEnumerable<(string Section, string Cle, object? Valeur)> Eclater(Dictionary<string, object> d)
    {
        foreach (var (cle, valeur) in d)
        {
            var point = cle.LastIndexOf('.');
            if (point < 0) yield return ("", cle, valeur);
            else yield return (cle[..point], cle[(point + 1)..], valeur);
        }
    }

    /// <summary>Demande le mot de passe maître (saisie masquée).</summary>
    public static string DemanderMotDePasse(string invite)
    {
        Console.Write(invite);
        return LireMasque();
    }

    private static string LireMasque()
    {
        var sb = new StringBuilder();
        while (true)
        {
            var k = Console.ReadKey(intercept: true);
            if (k.Key == ConsoleKey.Enter) break;
            if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; }
            else if (!char.IsControl(k.KeyChar)) sb.Append(k.KeyChar);
        }
        Console.WriteLine();
        return sb.ToString();
    }
}
