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
    archivee             INTEGER NOT NULL DEFAULT 0,
    infos_fixes          TEXT NOT NULL DEFAULT '',
    resume_famille       TEXT NOT NULL DEFAULT '',
    resume_normal        TEXT NOT NULL DEFAULT ''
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
CREATE TABLE IF NOT EXISTS resumes_archive (
    id           INTEGER PRIMARY KEY,
    personne_id  INTEGER NOT NULL REFERENCES personnes(id) ON DELETE CASCADE,
    texte        TEXT NOT NULL,
    motif        TEXT NOT NULL,
    cree_le      TEXT NOT NULL,
    mode         TEXT NOT NULL DEFAULT 'normal'
);
CREATE INDEX IF NOT EXISTS resumes_archive_personne ON resumes_archive(personne_id);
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
    cree_le        TEXT NOT NULL,
    mode           TEXT NOT NULL DEFAULT 'normal'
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
    cree_le     TEXT NOT NULL,
    mode        TEXT NOT NULL DEFAULT 'normal'
);
CREATE INDEX IF NOT EXISTS messages_avatar ON messages(bot_id, avatar_id, id);
CREATE TABLE IF NOT EXISTS objets_bot (
    id            INTEGER PRIMARY KEY,
    bot_id        INTEGER NOT NULL REFERENCES bots(id),
    nom           TEXT NOT NULL,
    role_id       INTEGER REFERENCES roles(id),
    item_uuid     TEXT NOT NULL,
    objet_uuid    TEXT,
    point_attache TEXT,
    lie_ao        INTEGER NOT NULL DEFAULT 0,
    cree_le       TEXT NOT NULL,
    maj_le        TEXT NOT NULL,
    UNIQUE (bot_id, nom)
);
CREATE TABLE IF NOT EXISTS commandes_hud (
    id        INTEGER PRIMARY KEY,
    bot_id    INTEGER NOT NULL REFERENCES bots(id),
    action    TEXT NOT NULL,
    item_uuid TEXT NOT NULL,
    cree_le   TEXT NOT NULL,
    fait_le   TEXT
);
CREATE TABLE IF NOT EXISTS etat_bot (
    bot_id  INTEGER PRIMARY KEY REFERENCES bots(id),
    mode    TEXT NOT NULL DEFAULT 'normal' CHECK (mode IN ('normal', 'family', 'intime')),
    maj     TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS sessions_bot (
    id                INTEGER PRIMARY KEY,
    bot_id            INTEGER NOT NULL REFERENCES bots(id),
    started_at        TEXT NOT NULL,
    stopped_at        TEXT,
    last_heartbeat_at TEXT NOT NULL,
    last_scene_summary TEXT NOT NULL DEFAULT '',
    pending_topics    TEXT NOT NULL DEFAULT ''
);
CREATE TABLE IF NOT EXISTS scenes_modes (
    bot_id  INTEGER NOT NULL REFERENCES bots(id),
    mode    TEXT NOT NULL CHECK (mode IN ('normal', 'family', 'intime')),
    resume  TEXT NOT NULL DEFAULT '',
    lignes  TEXT NOT NULL DEFAULT '[]',
    maj     TEXT NOT NULL,
    PRIMARY KEY (bot_id, mode)
);
CREATE TABLE IF NOT EXISTS resumes_modes (
    personne_id  INTEGER NOT NULL REFERENCES personnes(id) ON DELETE CASCADE,
    mode         TEXT NOT NULL CHECK (mode IN ('family', 'intime')),
    texte        TEXT NOT NULL DEFAULT '',
    verrouille   INTEGER NOT NULL DEFAULT 0,
    modifie_le   TEXT NOT NULL,
    PRIMARY KEY (personne_id, mode)
);
CREATE TABLE IF NOT EXISTS textes_bot (
    bot_id  INTEGER NOT NULL REFERENCES bots(id),
    cle     TEXT NOT NULL CHECK (cle IN ('contexte', 'exemples', 'rappel', 'rappel_calme')),
    texte   TEXT NOT NULL DEFAULT '',
    maj     TEXT NOT NULL,
    PRIMARY KEY (bot_id, cle)
);
CREATE TABLE IF NOT EXISTS migrations (
    cle      TEXT PRIMARY KEY,
    fait_le  TEXT NOT NULL
);
""";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Nom du bot = nom de son dossier (bots\MonBot → MonBot).</summary>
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

    // ---------- HUD porté (détacher / rattacher) ----------

    /// <summary>Identifiant d'élément d'inventaire du HUD de ce bot, ou vide s'il n'est pas enregistré.</summary>
    public static string LireHud(string dossierBot)
    {
        using var db = Ouvrir(Chemin(dossierBot));
        Structure(db);
        using var c = Cmd(db, "SELECT o.item_uuid FROM objets_bot o JOIN bots b ON b.id = o.bot_id WHERE b.nom = @n AND o.nom = 'HUD'", ("@n", NomBot(dossierBot)));
        return c.ExecuteScalar() as string ?? "";
    }

    /// <summary>Enregistre, ou remplace, l'identifiant du HUD de ce bot.</summary>
    public static void EnregistrerHud(string dossierBot, string itemUuid)
    {
        using var db = Ouvrir(Chemin(dossierBot));
        Structure(db);
        var bot = IdBot(db, NomBot(dossierBot));
        using var c = Cmd(db,
            "INSERT INTO objets_bot(bot_id, nom, item_uuid, cree_le, maj_le) VALUES(@b, 'HUD', @u, @d, @d) " +
            "ON CONFLICT(bot_id, nom) DO UPDATE SET item_uuid = excluded.item_uuid, maj_le = excluded.maj_le",
            ("@b", bot), ("@u", itemUuid), ("@d", Maintenant()));
        c.ExecuteNonQuery();
    }

    /// <summary>Demande au bot de détacher (« detache ») ou rattacher (« attache ») son HUD. Faux si aucun HUD n'est enregistré.</summary>
    public static bool DemanderHud(string dossierBot, string action)
    {
        using var db = Ouvrir(Chemin(dossierBot));
        Structure(db);
        using var c = Cmd(db,
            "INSERT INTO commandes_hud(bot_id, action, item_uuid, cree_le) " +
            "SELECT bot_id, @a, item_uuid, @d FROM objets_bot WHERE bot_id = (SELECT id FROM bots WHERE nom = @n) AND nom = 'HUD'",
            ("@a", action), ("@d", Maintenant()), ("@n", NomBot(dossierBot)));
        return c.ExecuteNonQuery() > 0;
    }

    /// <summary>Dernière action HUD demandée pour ce bot (« attache » ou « detache »), ou vide si aucune.</summary>
    public static string DerniereActionHud(string dossierBot)
    {
        using var db = Ouvrir(Chemin(dossierBot));
        Structure(db);
        using var c = Cmd(db,
            "SELECT c.action FROM commandes_hud c JOIN bots b ON b.id = c.bot_id WHERE b.nom = @n ORDER BY c.id DESC LIMIT 1",
            ("@n", NomBot(dossierBot)));
        return c.ExecuteScalar() as string ?? "";
    }

    /// <summary>Commandes HUD non encore exécutées pour ce bot, dans l'ordre d'arrivée.</summary>
    public static List<(long Id, string Action, string ItemUuid)> CommandesHudEnAttente(SqliteConnection db, long bot)
    {
        var res = new List<(long Id, string Action, string ItemUuid)>();
        using var c = Cmd(db, "SELECT id, action, item_uuid FROM commandes_hud WHERE bot_id = @b AND fait_le IS NULL ORDER BY id", ("@b", bot));
        using var r = c.ExecuteReader();
        while (r.Read()) res.Add((r.GetInt64(0), r.GetString(1), r.GetString(2)));
        return res;
    }

    /// <summary>Marque une commande HUD comme exécutée.</summary>
    public static void MarquerCommandeHudFaite(SqliteConnection db, long id)
    {
        using var c = Cmd(db, "UPDATE commandes_hud SET fait_le = @d WHERE id = @i", ("@d", Maintenant()), ("@i", id));
        c.ExecuteNonQuery();
    }

    // ------------------------------------------------------------ modes et perspectives (phase A)

    public const string ModeNormal = "normal", ModeFamily = "family", ModeIntime = "intime";
    /// <summary>Étiquette des notes partagées par Normal et Famille. Les notes intime ont l'étiquette « intime ».</summary>
    public const string ModePartage = "partage";

    /// <summary>Mode courant du bot (propriétaire). Stocké en base : il survit au redémarrage.</summary>
    public static string ModeCourant(SqliteConnection db, long bot)
    {
        using var c = Cmd(db, "SELECT mode FROM etat_bot WHERE bot_id = @b", ("@b", bot));
        return c.ExecuteScalar() as string ?? ModeNormal;
    }

    public static void EcrireModeCourant(SqliteConnection db, long bot, string mode)
    {
        using var c = Cmd(db, "INSERT INTO etat_bot(bot_id, mode, maj) VALUES(@b, @m, @d) ON CONFLICT(bot_id) DO UPDATE SET mode = @m, maj = @d",
            ("@b", bot), ("@m", mode), ("@d", Maintenant()));
        c.ExecuteNonQuery();
    }

    /// <summary>Lien (famille ou autre) et mode imposé d'une personne. Défaut : autre, sans mode imposé.</summary>
    public static (string Lien, string ModeImpose) LienPersonne(SqliteConnection db, long bot, string avatar)
    {
        using var c = Cmd(db, "SELECT lien, mode_impose FROM personnes WHERE bot_id = @b AND avatar_id = @a AND archivee = 0", ("@b", bot), ("@a", avatar));
        using var r = c.ExecuteReader();
        return r.Read() ? (r.GetString(0), r.GetString(1)) : ("autre", "");
    }

    // ------------------------------------------------------------ textes du bot : contexte, exemples, rappels (SQL)

    /// <summary>Texte d'un bot (contexte, exemples, rappel, rappel_calme). Vide s'il n'existe pas.</summary>
    public static string TexteBot(SqliteConnection db, long bot, string cle)
    {
        using var c = Cmd(db, "SELECT texte FROM textes_bot WHERE bot_id = @b AND cle = @c", ("@b", bot), ("@c", cle));
        return (c.ExecuteScalar() as string ?? "").Trim();
    }

    public static void EcrireTexte(SqliteConnection db, long bot, string cle, string texte)
    {
        using var c = Cmd(db, "INSERT INTO textes_bot(bot_id, cle, texte, maj) VALUES(@b, @c, @t, @d) " +
                              "ON CONFLICT(bot_id, cle) DO UPDATE SET texte = @t, maj = @d",
            ("@b", bot), ("@c", cle), ("@t", texte), ("@d", Iso(DateTime.UtcNow)));
        c.ExecuteNonQuery();
    }

    /// <summary>Lit un texte du bot depuis la base (prépare la base d'abord ; idempotent).</summary>
    public static string TexteDuBot(string dossierBot, string cle)
    {
        try
        {
            Preparer(dossierBot);
            using var db = Ouvrir(Chemin(dossierBot));
            return TexteBot(db, IdBot(db, NomBot(dossierBot)), cle);
        }
        catch (Exception ex)
        {
            Log.Warn($"Texte « {cle} » non lu (base indisponible : {ex.Message})");
            return "";
        }
    }

    /// <summary>Import unique des anciens fichiers contexte.txt, exemples.txt, rappel.txt, rappel_calme.txt. Copies gardées.</summary>
    private static void ImporterTextesUneFois(SqliteConnection db, long bot, string dossierBot)
    {
        var nom = NomBot(dossierBot);
        var copies = Path.Combine(Path.GetDirectoryName(Chemin(dossierBot))!, "sauvegardes");
        foreach (var (cle, fichier) in new[] { ("contexte", "contexte.txt"), ("exemples", "exemples.txt"), ("rappel", "rappel.txt"), ("rappel_calme", "rappel_calme.txt") })
        {
            var marque = "texte:" + cle + ":" + nom;
            using (var deja = Cmd(db, "SELECT COUNT(*) FROM migrations WHERE cle = @c", ("@c", marque)))
                if ((long)deja.ExecuteScalar()! > 0) continue;
            var chemin = Path.Combine(dossierBot, fichier);
            if (File.Exists(chemin))
            {
                var texte = File.ReadAllText(chemin).Trim();
                Directory.CreateDirectory(copies);
                File.Copy(chemin, Path.Combine(copies, cle + "-" + Stamp() + ".txt"));
                EcrireTexte(db, bot, cle, texte);
            }
            Cmd(db, "INSERT OR REPLACE INTO migrations(cle, fait_le) VALUES(@c, @d)", ("@c", marque), ("@d", Maintenant())).ExecuteNonQuery();
        }
    }

    // ------------------------------------------------------------ scènes, résumés et notes par mode (phase B)

    /// <summary>Scène sauvegardée d'un mode (résumé de scène et lignes récentes).</summary>
    public static (string Resume, List<string> Lignes) LireScene(SqliteConnection db, long bot, string mode)
    {
        using var c = Cmd(db, "SELECT resume, lignes FROM scenes_modes WHERE bot_id = @b AND mode = @m", ("@b", bot), ("@m", mode));
        using var r = c.ExecuteReader();
        if (!r.Read()) return ("", new List<string>());
        var lignes = System.Text.Json.JsonSerializer.Deserialize<List<string>>(r.GetString(1)) ?? new List<string>();
        return (r.GetString(0), lignes);
    }

    public static void EcrireScene(SqliteConnection db, long bot, string mode, string resume, IEnumerable<string> lignes)
    {
        using var c = Cmd(db, "INSERT INTO scenes_modes(bot_id, mode, resume, lignes, maj) VALUES(@b, @m, @r, @l, @d) " +
                              "ON CONFLICT(bot_id, mode) DO UPDATE SET resume = @r, lignes = @l, maj = @d",
            ("@b", bot), ("@m", mode), ("@r", resume),
            ("@l", System.Text.Json.JsonSerializer.Serialize(lignes.ToList())), ("@d", Iso(DateTime.UtcNow)));
        c.ExecuteNonQuery();
    }

    /// <summary>Identifiant de la personne (fiche active) pour un avatar, ou null.</summary>
    public static long? IdPersonne(SqliteConnection db, long bot, string avatar)
    {
        using var c = Cmd(db, "SELECT id FROM personnes WHERE bot_id = @b AND avatar_id = @a AND archivee = 0", ("@b", bot), ("@a", avatar));
        return c.ExecuteScalar() is long l ? l : null;
    }

    /// <summary>Résumé d'un mode à part (intime) et son interrupteur « mise à jour automatique » (1 par défaut).</summary>
    public static (string Texte, bool Auto) ResumeModeComplet(SqliteConnection db, long personne, string mode)
    {
        using var c = Cmd(db, "SELECT texte, auto FROM resumes_modes WHERE personne_id = @p AND mode = @m", ("@p", personne), ("@m", mode));
        using var r = c.ExecuteReader();
        return r.Read() ? (r.GetString(0), r.GetInt64(1) == 1) : ("", true);
    }

    /// <summary>
    /// Normal et Family partagent un seul résumé, le résumé général. Réunit les résumés Family écrits à part par les anciennes versions :
    /// le texte Family devient le résumé, et l'ancien texte Normal part entier dans les archives avant d'être remplacé.
    /// Rien n'est mélangé ni perdu. Sans résumé Family à part, ne fait rien.
    /// </summary>
    private static void ReunirResumesFamily(SqliteConnection db)
    {
        using (var n = Cmd(db, "SELECT COUNT(*) FROM resumes_modes WHERE mode = 'family'"))
            if ((long)n.ExecuteScalar()! == 0) return;
        Executer(db, "BEGIN IMMEDIATE");
        try
        {
            var tous = new List<(long Personne, string Texte, string Quand, string Jour, bool Auto)>();
            using (var c = Cmd(db, "SELECT personne_id, texte, modifie_le, jour, auto FROM resumes_modes WHERE mode = 'family'"))
            using (var r = c.ExecuteReader())
                while (r.Read()) tous.Add((r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt64(4) == 1));
            foreach (var f in tous)
            {
                var (general, _, auto) = ResumeComplet(db, f.Personne);
                if (f.Texte.Trim().Length > 0 && f.Texte.Trim() != general.Trim())
                {
                    if (general.Trim().Length > 0) ArchiverResume(db, f.Personne, general, "remplace");
                    using var up = Cmd(db,
                        "INSERT INTO resumes(personne_id, texte, manuel, modifie_le, jour) VALUES(@p, @t, 0, @d, @j) " +
                        "ON CONFLICT(personne_id) DO UPDATE SET texte = @t, modifie_le = @d, jour = @j",
                        ("@p", f.Personne), ("@t", f.Texte), ("@d", f.Quand), ("@j", f.Jour));
                    up.ExecuteNonQuery();
                }
                // Une mise à jour automatique arrêtée à la main reste arrêtée.
                if (auto && !f.Auto) SetResumeAuto(db, f.Personne, false, "");
            }
            Executer(db, "DELETE FROM resumes_modes WHERE mode = 'family'");
            Executer(db, "COMMIT");
        }
        catch { Executer(db, "ROLLBACK"); throw; }
    }

    /// <summary>Écrit le résumé d'un mode à part (intime). L'ancien part en archive, avec son mode.</summary>
    public static void EcrireResumeMode(SqliteConnection db, long personne, string mode, string texte, bool verrouille, string motif = "remplace")
    {
        var (ancien, _) = ResumeModeComplet(db, personne, mode);
        if (ancien.Length > 0 && ancien != texte) ArchiverResume(db, personne, ancien, motif, mode);
        using var c = Cmd(db, "INSERT INTO resumes_modes(personne_id, mode, texte, verrouille, modifie_le, jour) VALUES(@p, @m, @t, @v, @d, @j) " +
                              "ON CONFLICT(personne_id, mode) DO UPDATE SET texte = @t, verrouille = MAX(verrouille, @v), modifie_le = @d, jour = @j",
            ("@p", personne), ("@m", mode), ("@t", texte), ("@v", verrouille ? 1 : 0), ("@d", Iso(DateTime.UtcNow)), ("@j", JourMaintenant()));
        c.ExecuteNonQuery();
    }

    /// <summary>Note écrite à la main : 2000 caractères au plus. Trop longue ou vide : refusée, jamais coupée en silence.</summary>
    public static string NoteMain(string texte)
    {
        var t = TextTools.CollapseSpaces(texte);
        if (t.Length == 0) throw new ArgumentException("La note ne peut pas être vide.");
        if (t.Length > 2000) throw new ArgumentException($"La note fait {t.Length} caractères, 2000 au plus. Coupe-la en deux notes.");
        return t;
    }

    /// <summary>Note saisie à la main par le propriétaire : validée d'office, donc verrouillée.</summary>
    public static void AjouterNoteManuelle(SqliteConnection db, long personne, string texte, string mode)
    {
        using var c = Cmd(db, "INSERT INTO notes(personne_id, texte, origine, role_id, cree_le, archivee, mode, verrouillee) VALUES(@p, @t, 'proprietaire', NULL, @d, 0, @m, 1)",
            ("@p", personne), ("@t", NoteMain(texte)), ("@d", Iso(DateTime.UtcNow)), ("@m", mode));
        c.ExecuteNonQuery();
        if (mode != ModeIntime) Regenerer(db, personne);
    }

    public static void SetNoteArchivee(SqliteConnection db, long note, bool archivee)
    {
        using var c = Cmd(db, "UPDATE notes SET archivee = @a WHERE id = @i", ("@a", archivee ? 1 : 0), ("@i", note));
        c.ExecuteNonQuery();
    }

    /// <summary>Verrou : une note verrouillée n'est jamais changée ni archivée par l'automatique.</summary>
    public static void SetNoteVerrou(SqliteConnection db, long note, bool verrouillee)
    {
        using var c = Cmd(db, "UPDATE notes SET verrouillee = @v WHERE id = @i", ("@v", verrouillee ? 1 : 0), ("@i", note));
        c.ExecuteNonQuery();
    }

    // ------------------------------------------------------------ sessions et repères de temps (phase C)

    private static readonly TimeZoneInfo Paris = TrouverFuseau();

    private static TimeZoneInfo TrouverFuseau()
    {
        foreach (var id in new[] { "Europe/Paris", "Romance Standard Time" })
            if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone)) return zone;
        return TimeZoneInfo.Local;
    }

    private static string Iso(DateTime utc) => utc.ToUniversalTime().ToString("o");

    private static DateTime Lire(string texte) =>
        DateTime.Parse(texte, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime();

    /// <summary>Durée en français simple (pour le prompt).</summary>
    public static string Duree(TimeSpan d)
    {
        if (d.TotalMinutes < 2) return "quelques instants";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} minutes";
        if (d.TotalDays < 1) return $"{(int)d.TotalHours} heures";
        return $"{(int)d.TotalDays} jour(s)";
    }

    /// <summary>
    /// Démarre une session. Renvoie le texte « réveil » si le bot était arrêté avant (une seule fois, au premier prompt).
    /// Arrêt propre : stopped_at. Coupure nette : on prend le dernier battement (toutes les 60 s).
    /// </summary>
    public static string DemarrerSession(SqliteConnection db, long bot, string nomProprietaire)
    {
        var reveil = "";
        var maintenant = DateTime.UtcNow;
        using (var p = Cmd(db, "SELECT stopped_at, last_heartbeat_at FROM sessions_bot WHERE bot_id = @b ORDER BY id DESC LIMIT 1", ("@b", bot)))
        using (var r = p.ExecuteReader())
        {
            if (r.Read())
            {
                var arret = !r.IsDBNull(0) ? Lire(r.GetString(0)) : Lire(r.GetString(1));
                reveil = TexteReveil(maintenant - arret, nomProprietaire);
            }
        }
        using var ins = Cmd(db, "INSERT INTO sessions_bot(bot_id, started_at, last_heartbeat_at) VALUES(@b, @s, @s)",
            ("@b", bot), ("@s", Iso(maintenant)));
        ins.ExecuteNonQuery();
        return reveil;
    }

    public static void Battement(SqliteConnection db, long bot)
    {
        using var c = Cmd(db, "UPDATE sessions_bot SET last_heartbeat_at = @d WHERE id = (SELECT MAX(id) FROM sessions_bot WHERE bot_id = @b)",
            ("@b", bot), ("@d", Iso(DateTime.UtcNow)));
        c.ExecuteNonQuery();
    }

    public static void ArreterSession(SqliteConnection db, long bot)
    {
        using var c = Cmd(db, "UPDATE sessions_bot SET stopped_at = @d, last_heartbeat_at = @d WHERE id = (SELECT MAX(id) FROM sessions_bot WHERE bot_id = @b)",
            ("@b", bot), ("@d", Iso(DateTime.UtcNow)));
        c.ExecuteNonQuery();
    }

    public static string TexteReveil(TimeSpan absence, string nomProprietaire) =>
        $"Tu viens de te réveiller : tu étais hors ligne depuis {Duree(absence)}. Ne le raconte que si la conversation s'y prête. Tu ne réagis pas à ça toi-même : tu attends {(nomProprietaire.Length == 0 ? "qu'on" : $"que {nomProprietaire}")} te parle.";

    /// <summary>Repères : heure de Paris, moment de la journée, et temps depuis le dernier échange avec cette personne.</summary>
    public static string Reperes(DateTime? dernierEchangeUtc)
    {
        var maintenant = DateTime.UtcNow;
        var local = TimeZoneInfo.ConvertTimeFromUtc(maintenant, Paris);
        var moment = local.Hour switch
        {
            < 6 => "nuit", < 12 => "matin", < 14 => "midi", < 18 => "après-midi", < 22 => "soir", _ => "nuit",
        };
        var texte = $"Repères : il est {local:HH:mm} à Paris ({moment}).";
        if (dernierEchangeUtc is DateTime d) texte += $" Ton dernier échange avec cette personne remonte à {Duree(maintenant - d)}.";
        return texte;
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
        if (!colonnes.Contains("noyau"))
            Executer(db, "ALTER TABLE roles ADD COLUMN noyau TEXT NOT NULL DEFAULT ''");
        if (!colonnes.Contains("profil_normal"))
            Executer(db, "ALTER TABLE roles ADD COLUMN profil_normal TEXT NOT NULL DEFAULT ''");
        if (!colonnes.Contains("profil_family"))
            Executer(db, "ALTER TABLE roles ADD COLUMN profil_family TEXT NOT NULL DEFAULT ''");
        var colPersonnes = new HashSet<string>();
        using (var info2 = Cmd(db, "SELECT name FROM pragma_table_info('personnes')"))
        using (var r2 = info2.ExecuteReader())
            while (r2.Read()) colPersonnes.Add(r2.GetString(0));
        if (!colPersonnes.Contains("infos_fixes"))
        {
            Executer(db, "ALTER TABLE personnes ADD COLUMN infos_fixes TEXT NOT NULL DEFAULT ''");
            // Un résumé écrit à la main (ancien mode « manuel ») devient une info fixe : il n'est plus perdu.
            Executer(db, "UPDATE personnes SET infos_fixes = (SELECT texte FROM resumes WHERE resumes.personne_id = personnes.id AND resumes.manuel = 1) WHERE id IN (SELECT personne_id FROM resumes WHERE manuel = 1)");
            Executer(db, "UPDATE resumes SET manuel = 0");
        }
        if (!colPersonnes.Contains("resume_famille"))
            Executer(db, "ALTER TABLE personnes ADD COLUMN resume_famille TEXT NOT NULL DEFAULT ''");
        if (!colPersonnes.Contains("resume_normal"))
            Executer(db, "ALTER TABLE personnes ADD COLUMN resume_normal TEXT NOT NULL DEFAULT ''");
        if (!colPersonnes.Contains("lien"))
            Executer(db, "ALTER TABLE personnes ADD COLUMN lien TEXT NOT NULL DEFAULT 'autre'");
        if (!colPersonnes.Contains("mode_impose"))
            Executer(db, "ALTER TABLE personnes ADD COLUMN mode_impose TEXT NOT NULL DEFAULT ''");
        if (!colPersonnes.Contains("profil_intime"))
            Executer(db, "ALTER TABLE personnes ADD COLUMN profil_intime TEXT NOT NULL DEFAULT ''");
        // Le propriétaire est libre de son mode : un mode imposé sur sa fiche n'a pas de sens.
        Executer(db, "UPDATE personnes SET mode_impose = '' WHERE lien = 'proprietaire' AND mode_impose <> ''");
        // Journal : colonne « mode » (normal, family, intime) sur les échanges et les messages.
        foreach (var (table, colonne) in new[] { ("echanges", "mode"), ("messages", "mode") })
        {
            var cols = new HashSet<string>();
            using (var infoM = Cmd(db, $"SELECT name FROM pragma_table_info('{table}')"))
            using (var rM = infoM.ExecuteReader())
                while (rM.Read()) cols.Add(rM.GetString(0));
            if (!cols.Contains(colonne))
                Executer(db, $"ALTER TABLE {table} ADD COLUMN {colonne} TEXT NOT NULL DEFAULT 'normal'");
        }
        var colNotes = new HashSet<string>();
        using (var info3 = Cmd(db, "SELECT name FROM pragma_table_info('notes')"))
        using (var r3 = info3.ExecuteReader())
            while (r3.Read()) colNotes.Add(r3.GetString(0));
        if (!colNotes.Contains("mode"))
            Executer(db, "ALTER TABLE notes ADD COLUMN mode TEXT NOT NULL DEFAULT 'normal'");
        if (!colNotes.Contains("verrouillee"))
            Executer(db, "ALTER TABLE notes ADD COLUMN verrouillee INTEGER NOT NULL DEFAULT 0");
        // Normal et Famille partagent les mêmes notes : une seule étiquette « partage ». Les notes intime ne bougent pas.
        Executer(db, "UPDATE notes SET mode = 'partage' WHERE mode IN ('normal', 'family')");
        var colResumes = new HashSet<string>();
        using (var info4 = Cmd(db, "SELECT name FROM pragma_table_info('resumes_modes')"))
        using (var r4 = info4.ExecuteReader())
            while (r4.Read()) colResumes.Add(r4.GetString(0));
        if (!colResumes.Contains("jour"))
            Executer(db, "ALTER TABLE resumes_modes ADD COLUMN jour TEXT NOT NULL DEFAULT ''");
        // Interrupteur « mise à jour automatique » (1 par défaut). Les anciens verrous (correction à la main) sont levés une seule fois, à l'ajout de la colonne.
        var colAuto = new HashSet<string>();
        using (var infoAuto = Cmd(db, "SELECT name FROM pragma_table_info('resumes')"))
        using (var rAuto = infoAuto.ExecuteReader())
            while (rAuto.Read()) colAuto.Add(rAuto.GetString(0));
        if (!colAuto.Contains("auto"))
        {
            Executer(db, "ALTER TABLE resumes ADD COLUMN auto INTEGER NOT NULL DEFAULT 1");
            Executer(db, "UPDATE resumes SET manuel = 0");
        }
        var colAutoModes = new HashSet<string>();
        using (var infoAM = Cmd(db, "SELECT name FROM pragma_table_info('resumes_modes')"))
        using (var rAM = infoAM.ExecuteReader())
            while (rAM.Read()) colAutoModes.Add(rAM.GetString(0));
        if (!colAutoModes.Contains("auto"))
        {
            Executer(db, "ALTER TABLE resumes_modes ADD COLUMN auto INTEGER NOT NULL DEFAULT 1");
            Executer(db, "UPDATE resumes_modes SET verrouille = 0");
        }
        var colResumesGen = new HashSet<string>();
        using (var info5 = Cmd(db, "SELECT name FROM pragma_table_info('resumes')"))
        using (var r5 = info5.ExecuteReader())
            while (r5.Read()) colResumesGen.Add(r5.GetString(0));
        if (!colResumesGen.Contains("jour"))
            Executer(db, "ALTER TABLE resumes ADD COLUMN jour TEXT NOT NULL DEFAULT ''");
        // Mode d'un résumé archivé. Les anciennes archives viennent toutes du résumé général : « normal ».
        using (var info6 = Cmd(db, "SELECT COUNT(*) FROM pragma_table_info('resumes_archive') WHERE name = 'mode'"))
            if ((long)info6.ExecuteScalar()! == 0)
                Executer(db, "ALTER TABLE resumes_archive ADD COLUMN mode TEXT NOT NULL DEFAULT 'normal'");
        ReunirResumesFamily(db);
    }

    /// <summary>
    /// Appelée au démarrage d'un bot : crée la base si besoin, importe une seule fois les anciens fichiers
    /// et crée le rôle initial à partir de persona.txt, seulement si la base n'a aucun rôle. Ne lève jamais d'erreur (le journal la signale).
    /// </summary>
    public static void Preparer(string dossierBot)
    {
        try
        {
            using var db = Ouvrir(Chemin(dossierBot));
            Structure(db);
            var bot = IdBot(db, NomBot(dossierBot));
            ImporterAnciensFichiers(db, bot, dossierBot);
            ImporterTextesUneFois(db, bot, dossierBot);
            SynchroniserPersona(db, bot, dossierBot);
            ImporterDeclencheurs(db, bot, dossierBot);
        }
        catch (Exception ex)
        {
            Log.Error("Base des bots : préparation impossible", ex);
        }
    }

    /// <summary>Ajoute une note à une personne. Le contrôle des doublons est fait par l'appelant.</summary>
    public static void AjouterNote(SqliteConnection db, long personne, string texte, string origine, long? role, DateTime quand, string mode = ModePartage)
    {
        var propre = Nettoyer(texte);
        if (propre.Length == 0) return;
        using (var c = Cmd(db, "INSERT INTO notes(personne_id, texte, origine, role_id, cree_le, mode) VALUES(@p, @t, @o, @r, @d, @m)",
                   ("@p", personne), ("@t", propre), ("@o", origine), ("@r", role), ("@d", Maintenant(quand)), ("@m", mode)))
            c.ExecuteNonQuery();
        Regenerer(db, personne);
    }

    // ------------------------------------------------------------ imports

    /// <summary>
    /// Importe une seule fois, dans le rôle actif, les noms d'appel écrits dans config.toml.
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


        int touches;
        using (var maj = Cmd(db, "UPDATE roles SET noms = @n WHERE bot_id = @b AND actif = 1",
                   ("@n", Joindre(noms)), ("@b", bot)))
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
        // Une seule fois : sur une base sans rôle. Ensuite, c'est la base qui décide (onglet Rôles).
        using (var n = Cmd(db, "SELECT COUNT(*) FROM roles WHERE bot_id = @b", ("@b", bot)))
            if (n.ExecuteScalar() is long k && k > 0) return;
        var fichier = Path.Combine(dossierBot, "persona.txt");
        if (!File.Exists(fichier)) return;
        var texte = File.ReadAllText(fichier).Trim();
        if (texte.Length == 0) return;
        var nom = NomBot(dossierBot);
        using (var fait = Cmd(db, "SELECT fait_le FROM migrations WHERE cle = @c", ("@c", "persona-import:" + nom)))
            if (fait.ExecuteScalar() is string) return;
        CreerVersionRole(db, bot, "persona.txt", texte);
        var copies = Path.Combine(Path.GetDirectoryName(Chemin(dossierBot))!, "sauvegardes");
        Directory.CreateDirectory(copies);
        File.Copy(fichier, Path.Combine(copies, "persona-" + Stamp() + ".txt"));
        Cmd(db, "INSERT OR REPLACE INTO migrations(cle, fait_le) VALUES(@c, @d)", ("@c", "persona-import:" + nom), ("@d", Maintenant())).ExecuteNonQuery();
        Log.Info($"Base : persona.txt ({nom}) importé une seule fois. La personnalité se règle maintenant dans la page admin.");
    }

    /// <summary>Crée une nouvelle version du rôle et la rend active (une seule active par bot).</summary>
    public static long CreerVersionRole(SqliteConnection db, long bot, string nom, string persona, bool activer = true, string noms = "",
        string noyau = "", string profilNormal = "", string profilFamily = "")
    {
        long version;
        using (var v = Cmd(db, "SELECT IFNULL(MAX(version), 0) + 1 FROM roles WHERE bot_id = @b", ("@b", bot)))
            version = (long)v.ExecuteScalar()!;
        if (activer)
            using (var off = Cmd(db, "UPDATE roles SET actif = 0 WHERE bot_id = @b", ("@b", bot)))
                off.ExecuteNonQuery();
        long id;
        using (var ins = Cmd(db, "INSERT INTO roles(bot_id, nom, version, persona, actif, cree_le, noms, noyau, profil_normal, profil_family) VALUES(@b, @n, @v, @t, @a, @d, @nm, @ny, @pn, @pf)",
                   ("@b", bot), ("@n", nom), ("@v", version), ("@t", persona), ("@a", activer ? 1 : 0), ("@d", Maintenant()),
                   ("@nm", noms), ("@ny", noyau), ("@pn", profilNormal), ("@pf", profilFamily)))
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

    /// <summary>Désactive le rôle actif : le bot n'a plus de personnalité jusqu'à l'activation d'un autre rôle.</summary>
    public static void DesactiverRole(SqliteConnection db, long bot, long role)
    {
        using var c = Cmd(db, "UPDATE roles SET actif = 0 WHERE bot_id = @b AND id = @r", ("@b", bot), ("@r", role));
        c.ExecuteNonQuery();
    }

    /// <summary>
    /// Noms d'appel du rôle actif. Liste vide si le rôle n'en a pas :
    /// le config du bot sert alors de repli.
    /// </summary>
    public static List<string> DeclencheursPour(string dossierBot)
    {
        try
        {
            using var db = Ouvrir(Chemin(dossierBot));
            using var c = Cmd(db, "SELECT r.noms FROM roles r JOIN bots b ON b.id = r.bot_id WHERE b.nom = @n AND r.actif = 1",
                ("@n", NomBot(dossierBot)));
            using var r = c.ExecuteReader();
            if (!r.Read()) return new List<string>();
            // Une ligne ou une virgule par nom : les deux séparateurs sont acceptés.
            return r.GetString(0).Split(new[] { '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        }
        catch (Exception ex)
        {
            Log.Warn($"Noms d'appel lus depuis config.toml (base indisponible : {ex.Message})");
            return new List<string>();
        }
    }

    /// <summary>Rôle actif complet : persona (histoire), noyau court (toujours injecté), profils Normal et Family, noms.</summary>
    public sealed record RoleComplet(string Persona, string Noyau, string Normal, string Family, string Noms);

    public static RoleComplet RoleActif(string dossierBot)
    {
        try
        {
            using var db = Ouvrir(Chemin(dossierBot));
            using var c = Cmd(db, "SELECT r.persona, r.noyau, r.profil_normal, r.profil_family, r.noms FROM roles r JOIN bots b ON b.id = r.bot_id WHERE b.nom = @n AND r.actif = 1",
                ("@n", NomBot(dossierBot)));
            using var r = c.ExecuteReader();
            if (r.Read()) return new RoleComplet(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4));
            Log.Warn($"Aucun rôle actif en base pour {NomBot(dossierBot)} : le bot n'a pas de personnalité.");
            return new RoleComplet("", "", "", "", "");
        }
        catch (Exception ex)
        {
            Log.Warn($"Rôle illisible en base : {ex.Message}");
            return new RoleComplet("", "", "", "", "");
        }
    }

    /// <summary>Profil Intime détaillé : il n'existe que sur la fiche du propriétaire (lien « proprietaire »).</summary>
    public static string ProfilIntime(SqliteConnection db, long personne)
    {
        using var c = Cmd(db, "SELECT profil_intime FROM personnes WHERE id = @p", ("@p", personne));
        return c.ExecuteScalar() as string ?? "";
    }

    /// <summary>Nom affiché d'une personne dans sa fiche, ou vide.</summary>
    public static string NomAffiche(string dossierBot, string avatar)
    {
        try
        {
            using var db = Ouvrir(Chemin(dossierBot));
            using var c = Cmd(db, "SELECT p.nom_affiche FROM personnes p JOIN bots b ON b.id = p.bot_id WHERE b.nom = @n AND p.avatar_id = @a AND p.archivee = 0",
                ("@n", NomBot(dossierBot)), ("@a", avatar));
            return (c.ExecuteScalar() as string ?? "").Trim();
        }
        catch (Exception ex)
        {
            Log.Warn($"Nom de la personne non lu : {ex.Message}");
            return "";
        }
    }

    public static void EcrireProfilIntime(SqliteConnection db, long personne, string texte)
    {
        using var c = Cmd(db, "UPDATE personnes SET profil_intime = @t WHERE id = @p", ("@t", texte.Replace("\r", "").Trim()), ("@p", personne));
        c.ExecuteNonQuery();
    }

    /// <summary>Archive d'un résumé remplacé ou d'un bloc de synthèse : rien n'est effacé, on peut y revenir.</summary>
    public static void ArchiverResume(SqliteConnection db, long personne, string texte, string motif, string mode = ModeNormal)
    {
        using var c = Cmd(db, "INSERT INTO resumes_archive(personne_id, texte, motif, cree_le, mode) VALUES(@p, @t, @m, @d, @mo)",
            ("@p", personne), ("@t", texte), ("@m", motif), ("@d", Maintenant()), ("@mo", mode));
        c.ExecuteNonQuery();
    }

    /// <summary>Résumé de la personne : 10 lignes au plus, les notes actives les plus récentes. Toujours regénéré ; les infos fixes sont à part (infos_fixes).</summary>
    public static void Regenerer(SqliteConnection db, long personne)
    {
        // Le résumé est écrit par l'IA après chaque échange (SetResume). Ici, seulement le premier remplissage, sans IA :
        // un résumé déjà écrit, supprimé à la main ou arrêté n'est jamais refait à partir des notes.
        using (var deja = Cmd(db, "SELECT 1 FROM resumes WHERE personne_id = @p AND (texte <> '' OR jour <> '' OR auto = 0)", ("@p", personne)))
            if (deja.ExecuteScalar() is not null) return;
        var lignes = new List<string>();
        using (var c = Cmd(db, "SELECT texte FROM notes WHERE personne_id = @p AND archivee = 0 AND mode <> 'intime' ORDER BY id DESC LIMIT 10", ("@p", personne)))
        using (var r = c.ExecuteReader())
            while (r.Read()) lignes.Add(r.GetString(0));
        lignes.Reverse();
        using var up = Cmd(db,
            "INSERT INTO resumes(personne_id, texte, manuel, modifie_le) VALUES(@p, @t, 0, @d) " +
            "ON CONFLICT(personne_id) DO UPDATE SET texte = @t, manuel = 0, modifie_le = @d",
            ("@p", personne), ("@t", string.Join("\n", lignes)), ("@d", Maintenant()));
        up.ExecuteNonQuery();
    }

    /// <summary>Jour et heure locale (aaaa-mm-ddTHH:mm:ss) de la dernière écriture d'un résumé.</summary>
    public static string JourMaintenant() => DateTime.Now.ToString("s");

    /// <summary>Résumé général, son jour de mise à jour et son interrupteur « mise à jour automatique » (1 par défaut).</summary>
    public static (string Texte, string Jour, bool Auto) ResumeComplet(SqliteConnection db, long personne)
    {
        using var c = Cmd(db, "SELECT texte, jour, auto FROM resumes WHERE personne_id = @p", ("@p", personne));
        using var r = c.ExecuteReader();
        return r.Read() ? (r.GetString(0), r.GetString(1), r.GetInt64(2) == 1) : ("", "", true);
    }

    /// <summary>Jour de la dernière écriture d'un résumé de mode (vide si aucun).</summary>
    public static string ResumeModeJour(SqliteConnection db, long personne, string mode)
    {
        using var c = Cmd(db, "SELECT jour FROM resumes_modes WHERE personne_id = @p AND mode = @m", ("@p", personne), ("@m", mode));
        return c.ExecuteScalar() as string ?? "";
    }

    /// <summary>Correction faite à la main : le texte est remplacé, l'ancien part en archive. L'interrupteur automatique ne bouge pas.</summary>
    public static void SetResumeManuel(SqliteConnection db, long personne, string texte, string motif = "correction")
    {
        var lignes = texte.Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(10);
        var propre = string.Join("\n", lignes);
        var (ancien, _, _) = ResumeComplet(db, personne);
        if (ancien.Length > 0 && ancien != propre) ArchiverResume(db, personne, ancien, motif);
        using var up = Cmd(db,
            "INSERT INTO resumes(personne_id, texte, manuel, modifie_le, jour) VALUES(@p, @t, 0, @d, @j) " +
            "ON CONFLICT(personne_id) DO UPDATE SET texte = @t, modifie_le = @d, jour = @j",
            ("@p", personne), ("@t", propre), ("@d", Maintenant()), ("@j", JourMaintenant()));
        up.ExecuteNonQuery();
    }

    /// <summary>Interrupteur « mise à jour automatique ». Mode vide = résumé général ; sinon le résumé de ce mode (intime).</summary>
    public static void SetResumeAuto(SqliteConnection db, long personne, bool auto, string mode)
    {
        if (mode.Length == 0)
        {
            using var g = Cmd(db,
                "INSERT INTO resumes(personne_id, texte, manuel, modifie_le, jour, auto) VALUES(@p, '', 0, @d, '', @a) " +
                "ON CONFLICT(personne_id) DO UPDATE SET auto = @a",
                ("@p", personne), ("@d", Maintenant()), ("@a", auto ? 1 : 0));
            g.ExecuteNonQuery();
        }
        else
        {
            using var m = Cmd(db,
                "INSERT INTO resumes_modes(personne_id, mode, texte, verrouille, modifie_le, jour, auto) VALUES(@p, @m, '', 0, @d, '', @a) " +
                "ON CONFLICT(personne_id, mode) DO UPDATE SET auto = @a",
                ("@p", personne), ("@m", mode), ("@d", Maintenant()), ("@a", auto ? 1 : 0));
            m.ExecuteNonQuery();
        }
    }

    /// <summary>Résumé écrit par l'IA après un échange (10 lignes au plus). Remplace le précédent, sauf si l'interrupteur « mise à jour automatique » est arrêté.</summary>
    public static void SetResume(SqliteConnection db, long personne, string texte)
    {
        var lignes = texte.Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(10);
        using var up = Cmd(db,
            "INSERT INTO resumes(personne_id, texte, manuel, modifie_le, jour) VALUES(@p, @t, 0, @d, @j) " +
            "ON CONFLICT(personne_id) DO UPDATE SET texte = @t, modifie_le = @d, jour = @j WHERE resumes.auto = 1",
            ("@p", personne), ("@t", string.Join("\n", lignes)), ("@d", Maintenant()), ("@j", JourMaintenant()));
        up.ExecuteNonQuery();
    }

    /// <summary>Infos fixes sur la personne, saisies à la main. Elles ne sont jamais effacées par la génération du résumé.</summary>
    public static void SetInfosFixes(SqliteConnection db, long personne, string texte)
    {
        using var up = Cmd(db, "UPDATE personnes SET infos_fixes = @t WHERE id = @p",
            ("@t", texte.Replace("\r", "").Trim()), ("@p", personne));
        up.ExecuteNonQuery();
    }

    /// <summary>Histoire saisie à la main : colonne « resume_famille » ou « resume_normal ». Jamais touchée par le résumé automatique.</summary>
    public static void SetHistoire(SqliteConnection db, long personne, string colonne, string texte)
    {
        if (colonne is not ("resume_famille" or "resume_normal")) throw new ArgumentException("Colonne inconnue.");
        using var up = Cmd(db, $"UPDATE personnes SET {colonne} = @t WHERE id = @p",
            ("@t", texte.Replace("\r", "").Trim()), ("@p", personne));
        up.ExecuteNonQuery();
    }

    /// <summary>Histoires de la personne pour une réponse. Famille seulement si son lien est Famille ; normal (son passé) toujours, quel que soit le mode.</summary>
    public static (string Famille, string Normal) HistoiresPour(SqliteConnection db, long bot, string avatar)
    {
        var (lien, _) = LienPersonne(db, bot, avatar);
        if (IdPersonne(db, bot, avatar) is not long p) return ("", "");
        using var c = Cmd(db, "SELECT resume_famille, resume_normal FROM personnes WHERE id = @p", ("@p", p));
        using var r = c.ExecuteReader();
        if (!r.Read()) return ("", "");
        var famille = lien == "famille" ? r.GetString(0) : "";
        var normal = r.GetString(1);
        return (famille, normal);
    }

    /// <summary>Archive : chaque message vu (local ou IM), reçu ou envoyé par le bot. Texte brut.</summary>
    public static void JournaliserMessage(SqliteConnection db, long bot, string avatar, string nom, bool deBot, string canal, string texte, DateTime quand, string mode = "normal")
    {
        if (texte.Length == 0) return;
        using var c = Cmd(db, "INSERT INTO messages(bot_id, avatar_id, nom, de_bot, canal, texte, cree_le, mode) VALUES(@b, @a, @n, @d, @c, @t, @q, @m)",
            ("@b", bot), ("@a", avatar), ("@n", nom), ("@d", deBot ? 1 : 0), ("@c", canal), ("@t", texte), ("@q", Maintenant(quand)), ("@m", mode));
        c.ExecuteNonQuery();
    }

    /// <summary>Journal complet d'un échange. Le résumé (3 à 4 lignes) est ajouté plus tard.</summary>
    public static long JournaliserEchange(SqliteConnection db, long bot, long? role, long personne, string canal, string recu, string repondu, string mode = "normal")
    {
        using (var ins = Cmd(db,
                   "INSERT INTO echanges(bot_id, role_id, personne_id, canal, texte_recu, texte_repondu, cree_le, mode) VALUES(@b, @r, @p, @c, @x, @y, @d, @m)",
                   ("@b", bot), ("@r", role), ("@p", personne), ("@c", canal), ("@x", recu), ("@y", repondu), ("@d", Maintenant()), ("@m", mode)))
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
