using System.Globalization;
using Microsoft.Data.Sqlite;
using SLBot.Util;
using static SLBot.Memory.BaseBots;

namespace SLBot.Memory;

/// <summary>Fiche d'un avatar rencontré par le bot.</summary>
public sealed class AvatarRecord
{
    public string Id { get; set; } = "";
    public string UserName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Nickname { get; set; } = "";
    public List<string> Notes { get; set; } = new();
    public List<string> OwnerNotes { get; set; } = new();
    public DateTime FirstSeen { get; set; } = DateTime.Now;
    public DateTime LastSeen { get; set; } = DateTime.Now;
    public int Conversations { get; set; }
    /// <summary>Vrai si le bot a déjà parlé avec cette personne dans le chat local (pas seulement en IM).</summary>
    public bool MetInLocal { get; set; }
    /// <summary>Résumé de la personne (10 lignes au plus, séparées par des retours à la ligne). Vide si pas encore de note.</summary>
    public string Resume { get; set; } = "";
    /// <summary>Résumés des derniers échanges (3 à 4 lignes chacun), du plus ancien au plus récent.</summary>
    public List<string> Echanges { get; set; } = new();

    public string BestName => !string.IsNullOrWhiteSpace(DisplayName) ? DisplayName
        : !string.IsNullOrWhiteSpace(UserName) ? UserName : Id;
}

/// <summary>
/// Mémoire durable du bot, dans la base partagée (base\slbot.db, voir BaseBots).
/// Une personne = une ligne de « personnes » pour ce bot. Effacer une personne l'archive (ligne gardée, « archivee = 1 »).
/// Chaque écriture part tout de suite dans la base : il n'y a plus de sauvegarde différée.
/// </summary>
public sealed class MemoryStore : IDisposable
{
    private readonly SqliteConnection _db;
    private readonly long _bot;
    private readonly int _maxNotes;
    private readonly object _sync = new();

    public MemoryStore(string dossierBot, int maxNotes)
    {
        _maxNotes = maxNotes;
        _db = Ouvrir(Chemin(dossierBot));
        _bot = IdBot(_db, NomBot(dossierBot));
    }

    public void Dispose()
    {
        lock (_sync) _db.Dispose();
    }

    private static string T(string? s) => (s ?? "").Trim();

    private static DateTime Date(string s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : DateTime.Now;

    /// <summary>Identifiant interne de la personne active (non archivée) pour cet avatar.</summary>
    private long? IdPersonne(string avatarId)
    {
        using var c = Cmd(_db, "SELECT id FROM personnes WHERE bot_id = @b AND avatar_id = @a AND archivee = 0",
            ("@b", _bot), ("@a", avatarId));
        return c.ExecuteScalar() is long l ? l : null;
    }

    /// <summary>Rôle actif du bot (les notes écrites par l'IA y sont rattachées), ou null s'il n'y en a pas.</summary>
    private long? RoleActif()
    {
        using var c = Cmd(_db, "SELECT id FROM roles WHERE bot_id = @b AND actif = 1", ("@b", _bot));
        return c.ExecuteScalar() is long l ? l : null;
    }

    private AvatarRecord? Charger(long pid)
    {
        AvatarRecord rec;
        using (var c = Cmd(_db,
                   "SELECT avatar_id, nom_compte, nom_affiche, surnom, premiere_vue, derniere_vue, conversations, rencontree_en_local " +
                   "FROM personnes WHERE id = @p", ("@p", pid)))
        using (var r = c.ExecuteReader())
        {
            if (!r.Read()) return null;
            rec = new AvatarRecord
            {
                Id = r.GetString(0),
                UserName = r.GetString(1),
                DisplayName = r.GetString(2),
                Nickname = r.GetString(3),
                FirstSeen = Date(r.GetString(4)),
                LastSeen = Date(r.GetString(5)),
                Conversations = r.GetInt32(6),
                MetInLocal = r.GetInt64(7) == 1,
            };
        }
        using (var n = Cmd(_db, "SELECT texte, origine FROM notes WHERE personne_id = @p AND archivee = 0 ORDER BY id", ("@p", pid)))
        using (var r = n.ExecuteReader())
        {
            while (r.Read())
            {
                if (r.GetString(1) == "proprietaire") rec.OwnerNotes.Add(r.GetString(0));
                else rec.Notes.Add(r.GetString(0));
            }
        }
        using (var rs = Cmd(_db, "SELECT texte FROM resumes WHERE personne_id = @p", ("@p", pid)))
            rec.Resume = rs.ExecuteScalar() as string ?? "";
        using (var e = Cmd(_db, "SELECT resume FROM (SELECT id, resume FROM echanges WHERE personne_id = @p AND resume <> '' ORDER BY id DESC LIMIT 3) ORDER BY id",
                   ("@p", pid)))
        using (var r = e.ExecuteReader())
            while (r.Read()) rec.Echanges.Add(r.GetString(0));
        return rec;
    }

    private List<string> Textes(long pid, string origine)
    {
        var liste = new List<string>();
        using var c = Cmd(_db, "SELECT texte FROM notes WHERE personne_id = @p AND origine = @o AND archivee = 0",
            ("@p", pid), ("@o", origine));
        using var r = c.ExecuteReader();
        while (r.Read()) liste.Add(r.GetString(0));
        return liste;
    }

    /// <summary>Retourne la fiche (créée si besoin) et met à jour noms et date de visite.</summary>
    public AvatarRecord Touch(string id, string? userName, string? displayName)
    {
        lock (_sync)
        {
            var now = Maintenant();
            var pid = IdPersonne(id);
            if (pid is null)
            {
                using var ins = Cmd(_db,
                    "INSERT INTO personnes(bot_id, avatar_id, nom_compte, nom_affiche, premiere_vue, derniere_vue) VALUES(@b, @a, @u, @d, @n, @n)",
                    ("@b", _bot), ("@a", id), ("@u", T(userName)), ("@d", T(displayName)), ("@n", now));
                ins.ExecuteNonQuery();
                pid = IdPersonne(id);
            }
            else
            {
                using var upd = Cmd(_db,
                    "UPDATE personnes SET nom_compte = CASE WHEN @u = '' THEN nom_compte ELSE @u END, " +
                    "nom_affiche = CASE WHEN @d = '' THEN nom_affiche ELSE @d END, derniere_vue = @n WHERE id = @p",
                    ("@u", T(userName)), ("@d", T(displayName)), ("@n", now), ("@p", pid.Value));
                upd.ExecuteNonQuery();
            }
            return Charger(pid!.Value)!;
        }
    }

    public AvatarRecord? Get(string id)
    {
        lock (_sync)
        {
            var pid = IdPersonne(id);
            return pid is null ? null : Charger(pid.Value);
        }
    }

    public void CountConversation(string id, TimeSpan sinceLast)
    {
        lock (_sync)
        {
            var pid = IdPersonne(id);
            if (pid is null || sinceLast <= TimeSpan.FromMinutes(30)) return;
            using var c = Cmd(_db, "UPDATE personnes SET conversations = conversations + 1 WHERE id = @p", ("@p", pid.Value));
            c.ExecuteNonQuery();
        }
    }

    public void MarkMetInLocal(string id)
    {
        lock (_sync)
        {
            var pid = IdPersonne(id);
            if (pid is null) return;
            using var c = Cmd(_db, "UPDATE personnes SET rencontree_en_local = 1 WHERE id = @p AND rencontree_en_local = 0", ("@p", pid.Value));
            c.ExecuteNonQuery();
        }
    }

    /// <summary>Personne « connue » : rencontrée dans le chat local ou présentée par le propriétaire.</summary>
    public bool IsKnown(string id)
    {
        lock (_sync)
        {
            using var c = Cmd(_db,
                "SELECT COUNT(*) FROM personnes p WHERE p.bot_id = @b AND p.avatar_id = @a AND p.archivee = 0 AND (" +
                "p.rencontree_en_local = 1 OR EXISTS (SELECT 1 FROM notes n WHERE n.personne_id = p.id " +
                "AND n.origine = 'proprietaire' AND n.archivee = 0))",
                ("@b", _bot), ("@a", id));
            return (long)c.ExecuteScalar()! > 0;
        }
    }

    public void SetNickname(string id, string nickname)
    {
        nickname = TextTools.CollapseSpaces(nickname);
        if (nickname.Length == 0 || nickname.Length > 60) return;
        lock (_sync)
        {
            var pid = IdPersonne(id);
            if (pid is null) return;
            using var c = Cmd(_db, "UPDATE personnes SET surnom = @s WHERE id = @p AND surnom <> @s", ("@s", nickname), ("@p", pid.Value));
            if (c.ExecuteNonQuery() > 0) Log.Info($"Mémoire : surnom de {Charger(pid.Value)?.BestName} → « {nickname} »");
        }
    }

    public void AddNote(string id, string note, bool fromOwner = false)
    {
        note = Nettoyer(note);
        if (note.Length == 0) return;
        lock (_sync)
        {
            var pid = IdPersonne(id);
            if (pid is null) return;
            var origine = fromOwner ? "proprietaire" : "ia";
            if (Textes(pid.Value, origine).Any(n => TextTools.Normalize(n) == TextTools.Normalize(note))) return;
            AjouterNote(_db, pid.Value, note, origine, origine == "ia" ? RoleActif() : null, DateTime.Now);
            Log.Info($"Mémoire : note pour {Charger(pid.Value)?.BestName} → « {note} »");
        }
    }

    /// <summary>
    /// Fiche fournie par le propriétaire (connaissances.toml) : créée si besoin,
    /// surnom imposé, notes ajoutées comme « infos du propriétaire ». La personne est considérée comme déjà connue.
    /// </summary>
    public void ImportKnown(string id, string userName, string? nickname, IEnumerable<string> notes)
    {
        lock (_sync)
        {
            var now = Maintenant();
            var pid = IdPersonne(id);
            if (pid is null)
            {
                using var ins = Cmd(_db,
                    "INSERT INTO personnes(bot_id, avatar_id, nom_compte, premiere_vue, derniere_vue) VALUES(@b, @a, @u, @n, @n)",
                    ("@b", _bot), ("@a", id), ("@u", T(userName)), ("@n", now));
                ins.ExecuteNonQuery();
                pid = IdPersonne(id);
            }
            var p = pid!.Value;
            using (var u = Cmd(_db, "UPDATE personnes SET nom_compte = CASE WHEN nom_compte = '' THEN @u ELSE nom_compte END WHERE id = @p",
                       ("@u", T(userName)), ("@p", p)))
                u.ExecuteNonQuery();
            if (!string.IsNullOrWhiteSpace(nickname))
                using (var s = Cmd(_db, "UPDATE personnes SET surnom = @s WHERE id = @p", ("@s", nickname.Trim()), ("@p", p)))
                    s.ExecuteNonQuery();

            var existantes = Textes(p, "proprietaire").Select(TextTools.Normalize).ToHashSet();
            foreach (var raw in notes)
            {
                var note = Nettoyer(raw);
                if (note.Length == 0 || !existantes.Add(TextTools.Normalize(note))) continue;
                AjouterNote(_db, p, note, "proprietaire", null, DateTime.Now);
            }
            using var conv = Cmd(_db, "UPDATE personnes SET conversations = MAX(conversations, 1) WHERE id = @p", ("@p", p));
            conv.ExecuteNonQuery();
        }
    }

    public bool NeedsCompaction(string id)
    {
        lock (_sync)
        {
            var pid = IdPersonne(id);
            if (pid is null) return false;
            using var c = Cmd(_db, "SELECT COUNT(*) FROM notes WHERE personne_id = @p AND origine = 'ia' AND archivee = 0", ("@p", pid.Value));
            return (long)c.ExecuteScalar()! > _maxNotes;
        }
    }

    /// <summary>Remplace les notes de l'IA par leur version résumée. Les anciennes restent en archive.</summary>
    public void ReplaceNotes(string id, List<string> notes)
    {
        lock (_sync)
        {
            var pid = IdPersonne(id);
            if (pid is null) return;
            using (var arch = Cmd(_db, "UPDATE notes SET archivee = 1 WHERE personne_id = @p AND origine = 'ia' AND archivee = 0", ("@p", pid.Value)))
                arch.ExecuteNonQuery();
            var role = RoleActif();
            foreach (var n in notes.Select(TextTools.CollapseSpaces).Where(n => n.Length > 0).Take(_maxNotes))
                AjouterNote(_db, pid.Value, n, "ia", role, DateTime.Now);
        }
    }

    /// <summary>Efface une personne : elle est archivée (ses notes et ses échanges restent dans la base).</summary>
    public bool Forget(string id)
    {
        lock (_sync)
        {
            using var c = Cmd(_db, "UPDATE personnes SET archivee = 1 WHERE bot_id = @b AND avatar_id = @a AND archivee = 0",
                ("@b", _bot), ("@a", id));
            return c.ExecuteNonQuery() > 0;
        }
    }

    /// <summary>Recherche par UUID, nom d'utilisateur, nom affiché ou surnom (personnes actives seulement).</summary>
    public List<AvatarRecord> Find(string query)
    {
        var q = TextTools.Normalize(query.Trim());
        lock (_sync)
        {
            var exact = IdPersonne(query.Trim());
            if (exact is not null) return new() { Charger(exact.Value)! };

            var candidats = new List<long>();
            var noms = new List<(string compte, string affiche, string surnom)>();
            using (var c = Cmd(_db, "SELECT id, nom_compte, nom_affiche, surnom FROM personnes WHERE bot_id = @b AND archivee = 0", ("@b", _bot)))
            using (var r = c.ExecuteReader())
            {
                while (r.Read())
                {
                    var compte = TextTools.Normalize(r.GetString(1));
                    var affiche = TextTools.Normalize(r.GetString(2));
                    var surnom = TextTools.Normalize(r.GetString(3));
                    if (compte.Contains(q) || affiche.Contains(q) || (surnom.Length > 0 && surnom.Contains(q)))
                        candidats.Add(r.GetInt64(0));
                }
            }
            return candidats.Select(Charger).Where(x => x is not null).Select(x => x!).ToList();
        }
    }

    /// <summary>
    /// Journalise un échange complet (texte reçu et réponse) pour une personne connue. Renvoie l'identifiant de l'échange,
    /// ou null si la personne n'existe pas. Le résumé court est ajouté ensuite (SetResumeEchange).
    /// </summary>
    public long? JournaliserEchange(string avatarId, string canal, string recu, string repondu)
    {
        lock (_sync)
        {
            var pid = IdPersonne(avatarId);
            if (pid is null) return null;
            return BaseBots.JournaliserEchange(_db, _bot, RoleActif(), pid.Value, canal, recu, repondu);
        }
    }

    public void SetResumeEchange(long echange, string resume)
    {
        lock (_sync)
        {
            using var c = Cmd(_db, "UPDATE echanges SET resume = @r WHERE id = @e", ("@r", resume.Trim()), ("@e", echange));
            c.ExecuteNonQuery();
        }
    }

    /// <summary>Archive d'un message (local ou IM), reçu ou envoyé par le bot. Ne crée aucune personne.</summary>
    public void JournaliserMessage(string avatarId, string nom, bool deBot, string canal, string texte)
    {
        lock (_sync) BaseBots.JournaliserMessage(_db, _bot, avatarId, nom, deBot, canal, texte, DateTime.Now);
    }

    /// <summary>Sans effet : chaque écriture est déjà dans la base. Gardé pour les appels existants.</summary>
    public void SaveNow()
    {
    }
}
