using System.Globalization;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SLBot.Config;
using SLBot.Util;

namespace SLBot.Memory;

/// <summary>
/// Base SQLite unique pour tous les bots : « base\slbot.db », à côté du dossier « bots ».
/// Le schéma est créé au besoin. Les anciens fichiers (memoire\avatars.json, fiches\*.txt)
/// sont importés une seule fois, après copie de sauvegarde dans « base\sauvegardes ».
/// Le même schéma est dans sql\creer-base.sql (création manuelle, base vide).
/// </summary>
public static class BaseBots
{
    public const string Schema = """
CREATE TABLE IF NOT EXISTS bots (
    id       INTEGER PRIMARY KEY,
    nom      TEXT NOT NULL UNIQUE,
    cree_le  TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS roles (
    id       INTEGER PRIMARY KEY,
    bot_id   INTEGER NOT NULL REFERENCES bots(id),
    nom      TEXT NOT NULL,
    version  INTEGER NOT NULL,
    persona  TEXT NOT NULL,
    actif    INTEGER NOT NULL DEFAULT 0,
    cree_le  TEXT NOT NULL,
    noms         TEXT NOT NULL DEFAULT '',
    mots_intimes TEXT NOT NULL DEFAULT ''
);
CREATE UNIQUE INDEX IF NOT EXISTS roles_un_actif ON roles(bot_id) WHERE actif = 1;
CREATE TABLE IF NOT EXISTS personnes (
    id                   INTEGER PRIMARY KEY,
    bot_id               INTEGER NOT NULL REFERENCES bots(id),
    avatar_id            TEXT NOT NULL,
    nom_compte           TEXT NOT NULL DEFAULT '',
    nom_affiche          TEXT NOT NULL DEFAULT '',
    surnom               TEXT NOT NULL DEFAULT '',
    premiere_vue         TEXT NOT NULL,
    derniere_vue         TEXT NOT NULL,
    conversations        INTEGER NOT NULL DEFAULT 0,
    rencontree_en_local  INTEGER NOT NULL DEFAULT 0,
    archivee             INTEGER NOT NULL DEFAULT 0
);
CREATE UNIQUE INDEX IF NOT EXISTS personnes_actives ON personnes(bot_id, avatar_id) WHERE archivee = 0;
CREATE TABLE IF NOT EXISTS notes (
    id           INTEGER PRIMARY KEY,
    personne_id  INTEGER NOT NULL REFERENCES personnes(id) ON DELETE CASCADE,
    texte        TEXT NOT NULL,
    origine      TEXT NOT NULL CHECK (origine IN ('ia', 'proprietaire')),
    role_id      INTEGER REFERENCES roles(id),
    cree_le      TEXT NOT NULL,
    archivee     INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS notes_personne ON notes(personne_id, archivee);
CREATE TABLE IF NOT EXISTS resumes (
    personne_id  INTEGER PRIMARY KEY REFERENCES personnes(id) ON DELETE CASCADE,
    texte        TEXT NOT NULL,
    manuel       INTEGER NOT NULL DEFAULT 0,
    modifie_le   TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS fiches (
    id      INTEGER PRIMARY KEY,
    bot_id  INTEGER NOT NULL REFERENCES bots(id),
    titre   TEXT NOT NULL,
    noms    TEXT NOT NULL DEFAULT '',
    texte   TEXT NOT NULL,
    UNIQUE (bot_id, titre)
);
CREATE TABLE IF NOT EXISTS echanges (
    id             INTEGER PRIMARY KEY,
    bot_id         INTEGER NOT NULL REFERENCES bots(id),
    role_id        INTEGER REFERENCES roles(id),
    personne_id    INTEGER REFERENCES personnes(id) ON DELETE CASCADE,
    canal          TEXT NOT NULL,
    texte_recu     TEXT NOT NULL,
    texte_repondu  TEXT NOT NULL,
    resume         TEXT NOT NULL DEFAULT '',
    cree_le        TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS echanges_personne ON echanges(personne_id);
CREATE TABLE IF NOT EXISTS messages (
    id          INTEGER PRIMARY KEY,
    bot_id      INTEGER NOT NULL REFERENCES bots(id),
    avatar_id   TEXT NOT NULL,
    nom         TEXT NOT NULL,
    de_bot      INTEGER NOT NULL DEFAULT 0,
    canal       TEXT NOT NULL CHECK (canal IN ('local', 'IM')),
    texte       TEXT NOT NULL,
    cree_le     TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS messages_avatar ON messages(bot_id, avatar_id, id);
CREATE TABLE IF NOT EXISTS migrations (
    cle      TEXT PRIMARY KEY,
    fait_le  TEXT NOT NULL
);
""";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Nom du bot = nom de son dossier (bots\Motoh → Motoh).</summary>
    public static string NomBot(string dossierBot) => Path.GetFileName(dossierBot.TrimEnd('\\', '/'));

    /// <summary>Base partagée : base\slbot.db, à côté du dossier « bots ».</summary>
    public static string Chemin(string dossierBot) =>
        Path.Combine(Path.GetFullPath(Path.Combine(dossierBot, "..", "..")), "base", "slbot.db");

    public static SqliteConnection Ouvrir(string fichier)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(fichier)!);
        var db = new SqliteConnection($"Data Source={fichier}");
        db.Open();
        Executer(db, "PRAGMA busy_timeout = 5000;"); // plusieurs bots écrivent dans la même base
        Executer(db, "PRAGMA foreign_keys = ON;");
        Executer(db, "PRAGMA journal_mode = WAL;");
        return db;
    }

    public static void Executer(SqliteConnection db, string sql)
    {
        using var c = db.CreateCommand();
        c.CommandText = sql;
        c.ExecuteNonQuery();
    }

    public static SqliteCommand Cmd(SqliteConnection db, string sql, params (string nom, object? valeur)[] parametres)
    {
        var c = db.CreateCommand();
        c.CommandText = sql;
        foreach (var (nom, valeur) in parametres) c.Parameters.AddWithValue(nom, valeur ?? DBNull.Value);
        return c;
    }

    public static string Maintenant(DateTime? quand = null) =>
        (quand ?? DateTime.Now).ToString("o", CultureInfo.InvariantCulture);

    /// <summary>Met une note au format stocké : espaces réduits, 200 caractères au plus.</summary>
    public static string Nettoyer(string texte)
    {
        var t = TextTools.CollapseSpaces(texte);
        return t.Length > 200 ? t[..200] : t;
    }

    /// <summary>Crée le bot dans la base s'il n'existe pas encore, et renvoie son identifiant.</summary>
    public static long IdBot(SqliteConnection db, string nom)
    {
        using (var ins = Cmd(db, "INSERT OR IGNORE INTO bots(nom, cree_le) VALUES(@n, @d)", ("@n", nom), ("@d", Maintenant())))
            ins.ExecuteNonQuery();
        using var sel = Cmd(db, "SELECT id FROM bots WHERE nom = @n", ("@n", nom));
        return (long)sel.ExecuteScalar()!;
    }

    /// <summary>Crée les tables et ajoute les colonnes récentes à une base plus ancienne.</summary>
    public static void Structure(SqliteConnection db)
    {
        Executer(db, Schema);
        var colonnes = new HashSet<string>();
        using (var info = Cmd(db, "SELECT name FROM pragma_table_info('roles')"))
        using (var r = info.ExecuteReader())
            while (r.Read()) colonnes.Add(r.GetString(0));
        if (!colonnes.Contains("noms"))
            Executer(db, "ALTER TABLE roles ADD COLUMN noms TEXT NOT NULL DEFAULT ''");
        if (!colonnes.Contains("mots_intimes"))
            Executer(db, "ALTER TABLE roles ADD COLUMN mots_intimes TEXT NOT NULL DEFAULT ''");
    }

    /// <summary>
    /// Appelée au démarrage d'un bot : crée la base si besoin, importe une seule fois les anciens fichiers
    /// et crée le rôle initial à partir de persona.txt. Ne lève jamais d'erreur (le journal la signale).
    /// </summary>
    public static void Preparer(string dossierBot)
    {
        try
        {
            using var db = Ouvrir(Chemin(dossierBot));
            Structure(db);
            var bot = IdBot(db, NomBot(dossierBot));
            ImporterAnciensFichiers(db, bot, dossierBot);
            SynchroniserPersona(db, bot, dossierBot);
            ImporterDeclencheurs(db, bot, dossierBot);
        }
        catch (Exception ex)
        {
            Log.Error("Base des bots : préparation impossible", ex);
        }
    }

    /// <summary>Ajoute une note à une personne. Le contrôle des doublons est fait par l'appelant.</summary>
    public static void AjouterNote(SqliteConnection db, long personne, string texte, string origine, long? role, DateTime quand)
    {
        var propre = Nettoyer(texte);
        if (propre.Length == 0) return;
        using (var c = Cmd(db, "INSERT INTO notes(personne_id, texte, origine, role_id, cree_le) VALUES(@p, @t, @o, @r, @d)",
                   ("@p", personne), ("@t", propre), ("@o", origine), ("@r", role), ("@d", Maintenant(quand))))
            c.ExecuteNonQuery();
        Regenerer(db, personne);
    }

    // ------------------------------------------------------------ imports

    /// <summary>
    /// Importe une seule fois, dans le rôle actif, les noms d'appel et les mots du mode intime
    /// écrits dans config.toml (et bots.toml [intime] pour les mots).
    /// </summary>
    private static void ImporterDeclencheurs(SqliteConnection db, long bot, string dossierBot)
    {
        var cle = "declencheurs:" + NomBot(dossierBot);
        using (var deja = Cmd(db, "SELECT COUNT(*) FROM migrations WHERE cle = @c", ("@c", cle)))
            if ((long)deja.ExecuteScalar()! > 0) return;

        var fichier = Path.Combine(dossierBot, "config.toml");
        if (!File.Exists(fichier)) return;
        var c = MiniToml.Parse(File.ReadAllText(fichier), "config.toml");
        var noms = new List<string>();
        if (c.TryGetValue("bot.nom_affiche", out var aff)) noms.Add(Convert.ToString(aff) ?? "");
        noms.AddRange(Liste(c, "bot.surnoms_appel"));
        noms.AddRange(Liste(c, "ia.declencheurs_nom"));

        var commun = BotConfig.LireBotsToml(dossierBot);
        var mots = commun.ContainsKey("intime.mots_declencheurs")
            ? Liste(commun, "intime.mots_declencheurs")
            : Liste(c, "intime.mots_declencheurs");

        int touches;
        using (var maj = Cmd(db, "UPDATE roles SET noms = @n, mots_intimes = @m WHERE bot_id = @b AND actif = 1",
                   ("@n", Joindre(noms)), ("@m", Joindre(mots)), ("@b", bot)))
            touches = maj.ExecuteNonQuery();
        if (touches == 0) return; // pas encore de rôle actif : on réessaiera au prochain démarrage
        using (var fait = Cmd(db, "INSERT OR REPLACE INTO migrations(cle, fait_le) VALUES(@c, @d)", ("@c", cle), ("@d", Maintenant())))
            fait.ExecuteNonQuery();
    }

    private static List<string> Liste(Dictionary<string, object> d, string cle)
    {
        if (!d.TryGetValue(cle, out var v)) return new List<string>();
        return v switch
        {
            List<string> l => l,
            string s => new List<string> { s },
            _ => new List<string>(),
        };
    }

    private static string Joindre(IEnumerable<string> items) =>
        string.Join("\n", items.Select(s => s.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));

    private static List<string> Lignes(string texte) =>
        texte.Split('\n').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();

    /// <summary>
    /// Persona.txt est relu au démarrage. Si son texte a changé depuis la dernière fois, il devient une nouvelle version
    /// du rôle actif (l'ancienne reste disponible). Sinon, le rôle choisi dans la page admin n'est pas touché.
    /// </summary>
    private static void SynchroniserPersona(SqliteConnection db, long bot, string dossierBot)
    {
        var fichier = Path.Combine(dossierBot, "persona.txt");
        if (!File.Exists(fichier)) return;
        var texte = File.ReadAllText(fichier).Trim();
        if (texte.Length == 0) return;
        var nom = NomBot(dossierBot);
        var empreinte = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(texte)));
        using (var lu = Cmd(db, "SELECT fait_le FROM migrations WHERE cle = @c", ("@c", "persona:" + nom)))
            if (lu.ExecuteScalar() is string deja && deja == empreinte) return;
        CreerVersionRole(db, bot, "persona.txt", texte);
        Cmd(db, "INSERT OR REPLACE INTO migrations(cle, fait_le) VALUES(@c, @d)", ("@c", "persona:" + nom), ("@d", empreinte)).ExecuteNonQuery();
        Log.Info($"Base : persona.txt ({nom}) enregistré comme nouvelle version du rôle.");
    }

    /// <summary>Crée une nouvelle version du rôle et la rend active (une seule active par bot).</summary>
    public static long CreerVersionRole(SqliteConnection db, long bot, string nom, string persona, bool activer = true, string noms = "", string mots = "")
    {
        long version;
        using (var v = Cmd(db, "SELECT IFNULL(MAX(version), 0) + 1 FROM roles WHERE bot_id = @b", ("@b", bot)))
            version = (long)v.ExecuteScalar()!;
        if (activer)
            using (var off = Cmd(db, "UPDATE roles SET actif = 0 WHERE bot_id = @b", ("@b", bot)))
                off.ExecuteNonQuery();
        long id;
        using (var ins = Cmd(db, "INSERT INTO roles(bot_id, nom, version, persona, actif, cree_le, noms, mots_intimes) VALUES(@b, @n, @v, @t, @a, @d, @nm, @mi)",
                   ("@b", bot), ("@n", nom), ("@v", version), ("@t", persona), ("@a", activer ? 1 : 0), ("@d", Maintenant()),
                   ("@nm", noms), ("@mi", mots)))
            ins.ExecuteNonQuery();
        using (var last = Cmd(db, "SELECT last_insert_rowid()"))
            id = (long)last.ExecuteScalar()!;
        return id;
    }

    /// <summary>Activer un ancien rôle : il remplace le rôle actif. Renvoie faux si le rôle n'existe pas pour ce bot.</summary>
    public static bool ActiverRole(SqliteConnection db, long bot, long role)
    {
        using (var off = Cmd(db, "UPDATE roles SET actif = 0 WHERE bot_id = @b", ("@b", bot))) off.ExecuteNonQuery();
        int n;
        using (var on = Cmd(db, "UPDATE roles SET actif = 1 WHERE bot_id = @b AND id = @r", ("@b", bot), ("@r", role))) n = on.ExecuteNonQuery();
        return n > 0;
    }

    /// <summary>Désactive le rôle actif : le bot joue alors persona.txt (texte de repli) jusqu'à l'activation d'un autre rôle.</summary>
    public static void DesactiverRole(SqliteConnection db, long bot, long role)
    {
        using var c = Cmd(db, "UPDATE roles SET actif = 0 WHERE bot_id = @b AND id = @r", ("@b", bot), ("@r", role));
        c.ExecuteNonQuery();
    }

    /// <summary>
    /// Noms d'appel et mots du mode intime du rôle actif. Listes vides si le rôle n'en a pas :
    /// le config du bot sert alors de repli.
    /// </summary>
    public static (List<string> Noms, List<string> Mots) DeclencheursPour(string dossierBot)
    {
        try
        {
            using var db = Ouvrir(Chemin(dossierBot));
            using var c = Cmd(db, "SELECT r.noms, r.mots_intimes FROM roles r JOIN bots b ON b.id = r.bot_id WHERE b.nom = @n AND r.actif = 1",
                ("@n", NomBot(dossierBot)));
            using var r = c.ExecuteReader();
            if (!r.Read()) return (new List<string>(), new List<string>());
            return (Lignes(r.GetString(0)), Lignes(r.GetString(1)));
        }
        catch (Exception ex)
        {
            Log.Warn($"Noms d'appel lus depuis config.toml (base indisponible : {ex.Message})");
            return (new List<string>(), new List<string>());
        }
    }

    /// <summary>Persona du rôle actif du bot ; à défaut, le texte de repli (persona.txt).</summary>
    public static string PersonaPour(string dossierBot, string repli)
    {
        try
        {
            using var db = Ouvrir(Chemin(dossierBot));
            using var c = Cmd(db, "SELECT r.persona FROM roles r JOIN bots b ON b.id = r.bot_id WHERE b.nom = @n AND r.actif = 1",
                ("@n", NomBot(dossierBot)));
            return c.ExecuteScalar() as string ?? repli;
        }
        catch (Exception ex)
        {
            Log.Warn($"Persona lu depuis persona.txt (base indisponible : {ex.Message})");
            return repli;
        }
    }

    /// <summary>Résumé de la personne : 10 lignes au plus, les notes actives les plus récentes. Sauf résumé modifié à la main.</summary>
    public static void Regenerer(SqliteConnection db, long personne)
    {
        using (var manuel = Cmd(db, "SELECT manuel FROM resumes WHERE personne_id = @p", ("@p", personne)))
            if (manuel.ExecuteScalar() is long m && m == 1) return;
        var lignes = new List<string>();
        using (var c = Cmd(db, "SELECT texte FROM notes WHERE personne_id = @p AND archivee = 0 ORDER BY id DESC LIMIT 10", ("@p", personne)))
        using (var r = c.ExecuteReader())
            while (r.Read()) lignes.Add(r.GetString(0));
        lignes.Reverse();
        using var up = Cmd(db,
            "INSERT INTO resumes(personne_id, texte, manuel, modifie_le) VALUES(@p, @t, 0, @d) " +
            "ON CONFLICT(personne_id) DO UPDATE SET texte = @t, manuel = 0, modifie_le = @d",
            ("@p", personne), ("@t", string.Join("\n", lignes)), ("@d", Maintenant()));
        up.ExecuteNonQuery();
    }

    /// <summary>Écrit le résumé à la main : il n'est plus regénéré automatiquement.</summary>
    public static void ResumeManuel(SqliteConnection db, long personne, string texte)
    {
        var lignes = texte.Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(10);
        using var up = Cmd(db,
            "INSERT INTO resumes(personne_id, texte, manuel, modifie_le) VALUES(@p, @t, 1, @d) " +
            "ON CONFLICT(personne_id) DO UPDATE SET texte = @t, manuel = 1, modifie_le = @d",
            ("@p", personne), ("@t", string.Join("\n", lignes)), ("@d", Maintenant()));
        up.ExecuteNonQuery();
    }

    /// <summary>Archive : chaque message vu (local ou IM), reçu ou envoyé par le bot. Texte brut.</summary>
    public static void JournaliserMessage(SqliteConnection db, long bot, string avatar, string nom, bool deBot, string canal, string texte, DateTime quand)
    {
        if (texte.Length == 0) return;
        using var c = Cmd(db, "INSERT INTO messages(bot_id, avatar_id, nom, de_bot, canal, texte, cree_le) VALUES(@b, @a, @n, @d, @c, @t, @q)",
            ("@b", bot), ("@a", avatar), ("@n", nom), ("@d", deBot ? 1 : 0), ("@c", canal), ("@t", texte), ("@q", Maintenant(quand)));
        c.ExecuteNonQuery();
    }

    /// <summary>Journal complet d'un échange. Le résumé (3 à 4 lignes) est ajouté plus tard.</summary>
    public static long JournaliserEchange(SqliteConnection db, long bot, long? role, long personne, string canal, string recu, string repondu)
    {
        using (var ins = Cmd(db,
                   "INSERT INTO echanges(bot_id, role_id, personne_id, canal, texte_recu, texte_repondu, cree_le) VALUES(@b, @r, @p, @c, @x, @y, @d)",
                   ("@b", bot), ("@r", role), ("@p", personne), ("@c", canal), ("@x", recu), ("@y", repondu), ("@d", Maintenant())))
            ins.ExecuteNonQuery();
        using var last = Cmd(db, "SELECT last_insert_rowid()");
        return (long)last.ExecuteScalar()!;
    }

    private static void ImporterAnciensFichiers(SqliteConnection db, long bot, string dossierBot)
    {
        var nom = NomBot(dossierBot);
        var sauvegardes = Path.Combine(Path.GetDirectoryName(Chemin(dossierBot))!, "sauvegardes", nom);

        var avatars = Path.Combine(dossierBot, "memoire", "avatars.json");
        if (File.Exists(avatars) && !Fait(db, "avatars:" + nom))
        {
            Directory.CreateDirectory(sauvegardes);
            File.Copy(avatars, Path.Combine(sauvegardes, "avatars-" + Stamp() + ".json"), overwrite: false);
            var n = ImporterAvatars(db, bot, File.ReadAllText(avatars));
            Marquer(db, "avatars:" + nom);
            Log.Info($"Base : {n} fiche(s) de mémoire importée(s) depuis avatars.json ({nom}). Copie gardée dans base\\sauvegardes.");
        }

        var fiches = Path.Combine(dossierBot, "fiches");
        if (Directory.Exists(fiches) && !Fait(db, "fiches:" + nom))
        {
            var copie = Path.Combine(sauvegardes, "fiches-" + Stamp());
            Directory.CreateDirectory(copie);
            foreach (var f in Directory.GetFiles(fiches, "*.txt"))
                File.Copy(f, Path.Combine(copie, Path.GetFileName(f)), overwrite: true);
            var n = ImporterFiches(db, bot, fiches);
            Marquer(db, "fiches:" + nom);
            Log.Info($"Base : {n} fiche(s) de personnage importée(s) depuis fiches\\ ({nom}). Copie gardée dans base\\sauvegardes.");
        }
    }

    private static int ImporterAvatars(SqliteConnection db, long bot, string json)
    {
        var liste = JsonSerializer.Deserialize<List<AvatarRecord>>(json, JsonOpts) ?? new();
        var n = 0;
        foreach (var r in liste)
        {
            if (string.IsNullOrWhiteSpace(r.Id)) continue;
            using (var existe = Cmd(db, "SELECT COUNT(*) FROM personnes WHERE bot_id = @b AND avatar_id = @a AND archivee = 0",
                       ("@b", bot), ("@a", r.Id)))
                if ((long)existe.ExecuteScalar()! > 0) continue;

            using (var ins = Cmd(db,
                       "INSERT INTO personnes(bot_id, avatar_id, nom_compte, nom_affiche, surnom, premiere_vue, derniere_vue, conversations, rencontree_en_local) " +
                       "VALUES(@b, @a, @u, @d, @s, @p, @l, @c, @m)",
                       ("@b", bot), ("@a", r.Id), ("@u", r.UserName ?? ""), ("@d", r.DisplayName ?? ""), ("@s", r.Nickname ?? ""),
                       ("@p", Maintenant(r.FirstSeen)), ("@l", Maintenant(r.LastSeen)), ("@c", r.Conversations), ("@m", r.MetInLocal ? 1 : 0)))
                ins.ExecuteNonQuery();

            long pid;
            using (var last = Cmd(db, "SELECT last_insert_rowid()"))
                pid = (long)last.ExecuteScalar()!;

            foreach (var t in r.Notes) AjouterNote(db, pid, t, "ia", null, r.LastSeen);
            foreach (var t in r.OwnerNotes) AjouterNote(db, pid, t, "proprietaire", null, r.LastSeen);
            n++;
        }
        return n;
    }

    private static int ImporterFiches(SqliteConnection db, long bot, string dossier)
    {
        var n = 0;
        foreach (var f in Directory.GetFiles(dossier, "*.txt").OrderBy(x => x))
        {
            try
            {
                var lignes = File.ReadAllLines(f).ToList();
                var titre = Path.GetFileNameWithoutExtension(f);
                var noms = "";
                if (lignes.Count > 0 && TextTools.Normalize(lignes[0]).TrimStart().StartsWith("noms"))
                {
                    var colon = lignes[0].IndexOf(':');
                    if (colon >= 0) noms = lignes[0][(colon + 1)..].Trim();
                    lignes.RemoveAt(0);
                }
                var texte = string.Join("\n", lignes).Trim();
                if (texte.Length == 0) continue;
                using var ins = Cmd(db, "INSERT OR IGNORE INTO fiches(bot_id, titre, noms, texte) VALUES(@b, @t, @n, @x)",
                    ("@b", bot), ("@t", titre), ("@n", noms), ("@x", texte));
                n += ins.ExecuteNonQuery();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Fiche illisible {Path.GetFileName(f)} : {ex.Message}");
            }
        }
        return n;
    }

    private static bool Fait(SqliteConnection db, string cle)
    {
        using var c = Cmd(db, "SELECT COUNT(*) FROM migrations WHERE cle = @c", ("@c", cle));
        return (long)c.ExecuteScalar()! > 0;
    }

    private static void Marquer(SqliteConnection db, string cle)
    {
        using var c = Cmd(db, "INSERT OR REPLACE INTO migrations(cle, fait_le) VALUES(@c, @d)", ("@c", cle), ("@d", Maintenant()));
        c.ExecuteNonQuery();
    }

    private static string Stamp() => DateTime.Now.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture);
}
