using System.Text;
using Microsoft.Data.Sqlite;

namespace SLBot.Memory;

/// <summary>
/// Fusion d'une sauvegarde complète dans la base du PC cible.
/// Règles : sauvegarde préalable ; rien n'est effacé ; un doublon n'est jamais ajouté deux fois ;
/// un conflit (texte ou réglage différent) est signalé et le PC cible garde sa valeur ;
/// les modes Normal, Family et Intime restent séparés ; les clés ne passent pas ici (import chiffré à part).
/// </summary>
public static class FusionBase
{
    public sealed record Resultat(bool Ok, string Message);

    /// <summary>Tables non fusionnées (état temporaire ou configuration). Elles sont nommées dans le rapport.</summary>
    private static readonly string[] NonFusionnees =
    {
        "sessions_bot", "commandes_hud", "objets_bot", "etat_bot", "scenes_modes", "textes_bot", "migrations",
        "secrets (passent par l'import des clés)",
    };

    private sealed class Rapport
    {
        public readonly Dictionary<string, int> Ajoutes = new();
        public readonly Dictionary<string, int> Doublons = new();
        public readonly List<string> Conflits = new();

        public void Ajout(string table, int n = 1) => Ajoutes[table] = (Ajoutes.TryGetValue(table, out var v) ? v : 0) + n;
        public void Doublon(string table, int n = 1) => Doublons[table] = (Doublons.TryGetValue(table, out var v) ? v : 0) + n;

        public string Resume()
        {
            var sb = new StringBuilder();
            sb.AppendLine("Ajoutés : " + Dict(Ajoutes) + ".");
            sb.AppendLine("Doublons ignorés : " + Dict(Doublons) + ".");
            sb.AppendLine($"Conflits signalés (le PC cible garde sa valeur, à trancher à la main) : {Conflits.Count}.");
            foreach (var c in Conflits.Take(30)) sb.AppendLine("  - " + c);
            return sb.ToString();
        }

        private static string Dict(Dictionary<string, int> d) =>
            d.Count == 0 ? "aucun" : string.Join(", ", d.Select(kv => kv.Key + " " + kv.Value));
    }

    /// <summary>Lecture seule : intégrité et contenu par bot et par mode, affichés avant toute fusion.</summary>
    public static string Verifier(string fichier)
    {
        if (!File.Exists(fichier)) return "Fichier introuvable : " + fichier;
        try
        {
            using var src = new SqliteConnection($"Data Source={fichier};Mode=ReadOnly");
            src.Open();
            var integrite = T(Scalaire(src, "PRAGMA integrity_check")) ?? "";
            if (integrite != "ok") return "Fichier refusé : contrôle d'intégrité échoué (" + integrite + "). Rien ne sera importé.";
            return "Fichier valide (intégrité ok). Contenu :\n" + Compte(src);
        }
        catch (SqliteException ex) { return "Fichier illisible : " + ex.Message; }
    }

    public static Resultat Fusionner(SqliteConnection db, string fichier, string dossierSauvegarde)
    {
        if (!File.Exists(fichier)) return new Resultat(false, "Fichier introuvable : " + fichier + ". Rien n'a été importé.");
        try
        {
            using var verif = new SqliteConnection($"Data Source={fichier};Mode=ReadOnly");
            verif.Open();
            if (T(Scalaire(verif, "PRAGMA integrity_check")) != "ok")
                return new Resultat(false, "Fichier refusé : contrôle d'intégrité échoué. Rien n'a été importé.");
        }
        catch (SqliteException ex) { return new Resultat(false, "Fichier illisible : " + ex.Message + ". Rien n'a été importé."); }

        BaseBots.Structure(db);
        ConfigBase.Structure(db);
        var avant = Compte(db);
        var sauvegarde = Sauvegarde.Creer(db, dossierSauvegarde, "avant-fusion");
        if (!sauvegarde.Ok) return new Resultat(false, "Sauvegarde préalable impossible : fusion annulée. " + sauvegarde.Message);

        // Le fichier source n'est jamais modifié : on travaille sur une copie temporaire.
        var copie = Path.Combine(Path.GetTempPath(), "slbot-fusion-" + Guid.NewGuid().ToString("N") + ".db");
        var rapport = new Rapport();
        try
        {
            File.Copy(fichier, copie);
            using (var c = new SqliteConnection($"Data Source={copie}"))
            {
                c.Open();
                BaseBots.Structure(c);     // mise à niveau de la copie seulement, si le fichier est plus ancien
                ConfigBase.Structure(c);
            }
            BaseBots.Executer(db, "ATTACH DATABASE '" + copie.Replace("'", "''") + "' AS src");
            try
            {
                BaseBots.Executer(db, "BEGIN IMMEDIATE");
                try
                {
                    FusionnerTout(db, rapport);
                    BaseBots.Executer(db, "COMMIT");
                }
                catch (Exception)
                {
                    BaseBots.Executer(db, "ROLLBACK");
                    throw;
                }
            }
            finally
            {
                BaseBots.Executer(db, "DETACH DATABASE src");
            }
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.WriteLine("Fusion : échec : " + ex);
            return new Resultat(false,
                "Fusion annulée, rien de cette tentative n'a été gardé (" + ex.GetType().Name + " : " + ex.Message + "). " +
                "Sauvegarde préalable : " + sauvegarde.Message.Split('\n')[0]);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { File.Delete(copie); } catch (IOException) { /* fichier temporaire : sans conséquence */ }
        }

        var apres = Compte(db);
        return new Resultat(true,
            "Fusion terminée.\n" + rapport.Resume() +
            "Sauvegarde préalable : " + sauvegarde.Message.Split('\n')[0] + "\n" +
            "Avant :\n" + avant + "Après :\n" + apres +
            "Non fusionnées : " + string.Join(", ", NonFusionnees) + ".");
    }

    private static void FusionnerTout(SqliteConnection db, Rapport r)
    {
        // 1. Bots
        r.Ajout("bots", Exec(db, "INSERT OR IGNORE INTO main.bots (nom, cree_le) SELECT nom, cree_le FROM src.bots"));
        var botMap = new Dictionary<long, long>();
        var botsCible = Lignes(db, "SELECT id, nom FROM main.bots");
        foreach (var b in Lignes(db, "SELECT id, nom FROM src.bots"))
            botMap[N(b[0])] = N(botsCible.First(x => T(x[1]) == T(b[1]))[0]);

        // 2. Rôles : ajoutés inactifs, pour ne pas toucher au rôle actif du PC cible
        var roleMap = new Dictionary<long, long>();
        foreach (var ro in Lignes(db, "SELECT id, bot_id, nom, version, persona, cree_le, noms, mots_intimes FROM src.roles ORDER BY id"))
        {
            var bot = botMap[N(ro[1])];
            var existe = Lignes(db, "SELECT id FROM main.roles WHERE bot_id = @b AND nom = @n AND version = @v",
                ("@b", bot), ("@n", T(ro[2])), ("@v", N(ro[3])));
            if (existe.Count > 0) { roleMap[N(ro[0])] = N(existe[0][0]); r.Doublon("rôles"); continue; }
            Exec(db, "INSERT INTO main.roles (bot_id, nom, version, persona, actif, cree_le, noms, mots_intimes) VALUES (@b, @n, @v, @p, 0, @c, @no, @mi)",
                ("@b", bot), ("@n", T(ro[2])), ("@v", N(ro[3])), ("@p", T(ro[4])), ("@c", T(ro[5])), ("@no", T(ro[6])), ("@mi", T(ro[7])));
            roleMap[N(ro[0])] = Dernier(db);
            r.Ajout("rôles");
        }

        // 3. Personnes : même bot et même avatar = même personne. Champs vides complétés ; champs différents signalés.
        var personneMap = new Dictionary<long, long>();
        const string colsPersonnes = "id, bot_id, avatar_id, nom_compte, nom_affiche, surnom, premiere_vue, derniere_vue, conversations, rencontree_en_local, archivee, infos_fixes, resume_famille, resume_normal";
        foreach (var p in Lignes(db, $"SELECT {colsPersonnes} FROM src.personnes ORDER BY id"))
        {
            var bot = botMap[N(p[1])];
            var avatar = T(p[2]) ?? "";
            var existe = Lignes(db, "SELECT id FROM main.personnes WHERE bot_id = @b AND avatar_id = @a ORDER BY archivee, id LIMIT 1",
                ("@b", bot), ("@a", avatar));
            if (existe.Count == 0)
            {
                Exec(db, "INSERT INTO main.personnes (bot_id, avatar_id, nom_compte, nom_affiche, surnom, premiere_vue, derniere_vue, conversations, rencontree_en_local, archivee, infos_fixes, resume_famille, resume_normal) " +
                         "VALUES (@b, @a, @nc, @na, @s, @pv, @dv, @cv, @loc, @arch, @inf, @rf, @rn)",
                    ("@b", bot), ("@a", avatar), ("@nc", T(p[3])), ("@na", T(p[4])), ("@s", T(p[5])), ("@pv", T(p[6])), ("@dv", T(p[7])),
                    ("@cv", N(p[8])), ("@loc", N(p[9])), ("@arch", N(p[10])), ("@inf", T(p[11])), ("@rf", T(p[12])), ("@rn", T(p[13])));
                personneMap[N(p[0])] = Dernier(db);
                r.Ajout("personnes");
                continue;
            }
            var cible = N(existe[0][0]);
            personneMap[N(p[0])] = cible;
            r.Doublon("personnes");
            var libelle = T(p[4]) ?? avatar;
            Complete(db, r, cible, "nom_affiche", T(p[4]), libelle);
            Complete(db, r, cible, "surnom", T(p[5]), libelle);
            Complete(db, r, cible, "infos_fixes", T(p[11]), libelle);
            Complete(db, r, cible, "resume_famille", T(p[12]), libelle);
            Complete(db, r, cible, "resume_normal", T(p[13]), libelle);
            Exec(db, "UPDATE main.personnes SET conversations = MAX(conversations, @cv), derniere_vue = MAX(derniere_vue, @dv) WHERE id = @i",
                ("@cv", N(p[8])), ("@dv", T(p[7]) ?? ""), ("@i", cible));
        }

        // 4. Échanges : le mode est copié tel quel ; Normal, Family et Intime restent séparés.
        foreach (var e in Lignes(db, "SELECT bot_id, role_id, personne_id, canal, texte_recu, texte_repondu, resume, cree_le, mode FROM src.echanges ORDER BY id"))
        {
            var bot = botMap[N(e[0])];
            var role = Mappe(roleMap, e[1]);
            var personne = Mappe(personneMap, e[2]);
            var dejaLa = Lignes(db,
                "SELECT COUNT(*) FROM main.echanges WHERE bot_id = @b AND mode = @m AND canal = @k AND texte_recu = @r AND texte_repondu = @p AND cree_le = @c AND IFNULL(personne_id, -1) = @pe",
                ("@b", bot), ("@m", T(e[8])), ("@k", T(e[3])), ("@r", T(e[4])), ("@p", T(e[5])), ("@c", T(e[7])), ("@pe", personne ?? -1));
            if (N(dejaLa[0][0]) > 0) { r.Doublon("échanges"); continue; }
            Exec(db, "INSERT INTO main.echanges (bot_id, role_id, personne_id, canal, texte_recu, texte_repondu, resume, cree_le, mode) VALUES (@b, @ro, @pe, @k, @r, @p, @re, @c, @m)",
                ("@b", bot), ("@ro", role), ("@pe", personne), ("@k", T(e[3])), ("@r", T(e[4])), ("@p", T(e[5])), ("@re", T(e[6])), ("@c", T(e[7])), ("@m", T(e[8])));
            r.Ajout("échanges");
        }

        // 5. Messages : même bot, avatar, nom, sens, canal, texte, date et mode = doublon.
        foreach (var m in Lignes(db, "SELECT bot_id, avatar_id, nom, de_bot, canal, texte, cree_le, mode FROM src.messages ORDER BY id"))
        {
            var bot = botMap[N(m[0])];
            var dejaLa = Lignes(db,
                "SELECT COUNT(*) FROM main.messages WHERE bot_id = @b AND avatar_id = @a AND nom = @n AND de_bot = @d AND canal = @k AND texte = @t AND cree_le = @c AND mode = @m",
                ("@b", bot), ("@a", T(m[1])), ("@n", T(m[2])), ("@d", N(m[3])), ("@k", T(m[4])), ("@t", T(m[5])), ("@c", T(m[6])), ("@m", T(m[7])));
            if (N(dejaLa[0][0]) > 0) { r.Doublon("messages"); continue; }
            Exec(db, "INSERT INTO main.messages (bot_id, avatar_id, nom, de_bot, canal, texte, cree_le, mode) VALUES (@b, @a, @n, @d, @k, @t, @c, @m)",
                ("@b", bot), ("@a", T(m[1])), ("@n", T(m[2])), ("@d", N(m[3])), ("@k", T(m[4])), ("@t", T(m[5])), ("@c", T(m[6])), ("@m", T(m[7])));
            r.Ajout("messages");
        }

        // 6. Notes : doublon si même personne, texte, origine, date et état d'archivage.
        foreach (var n in Lignes(db, "SELECT personne_id, texte, origine, role_id, cree_le, archivee FROM src.notes ORDER BY id"))
        {
            var personne = Mappe(personneMap, n[0]);
            if (personne is null) { r.Conflits.Add("une note n'a pas de personne correspondante : non ajoutée."); continue; }
            var existe = Lignes(db, "SELECT archivee FROM main.notes WHERE personne_id = @p AND texte = @t AND origine = @o AND cree_le = @c",
                ("@p", personne.Value), ("@t", T(n[1])), ("@o", T(n[2])), ("@c", T(n[4])));
            if (existe.Count > 0)
            {
                if (N(existe[0][0]) == N(n[5])) r.Doublon("notes");
                else r.Conflits.Add($"note « {Extrait(T(n[1]))} » : archivée d'un côté seulement. Le PC cible garde son état.");
                continue;
            }
            Exec(db, "INSERT INTO main.notes (personne_id, texte, origine, role_id, cree_le, archivee) VALUES (@p, @t, @o, @ro, @c, @a)",
                ("@p", personne.Value), ("@t", T(n[1])), ("@o", T(n[2])), ("@ro", Mappe(roleMap, n[3])), ("@c", T(n[4])), ("@a", N(n[5])));
            r.Ajout("notes");
        }

        // 7. Fiches : même bot et même titre. Texte différent = conflit, le PC cible garde sa version.
        foreach (var f in Lignes(db, "SELECT bot_id, titre, noms, texte FROM src.fiches ORDER BY id"))
        {
            var bot = botMap[N(f[0])];
            var existe = Lignes(db, "SELECT texte FROM main.fiches WHERE bot_id = @b AND titre = @t", ("@b", bot), ("@t", T(f[1])));
            if (existe.Count == 0)
            {
                Exec(db, "INSERT INTO main.fiches (bot_id, titre, noms, texte) VALUES (@b, @t, @no, @x)",
                    ("@b", bot), ("@t", T(f[1])), ("@no", T(f[2])), ("@x", T(f[3])));
                r.Ajout("fiches");
            }
            else if (T(existe[0][0]) == T(f[3])) r.Doublon("fiches");
            else r.Conflits.Add($"fiche « {T(f[1])} » : texte différent. Le PC cible garde sa version.");
        }

        // 8. Résumés par personne et par mode (famille, intime) : même logique, mode jamais mélangé.
        foreach (var rs in Lignes(db, "SELECT personne_id, texte, manuel, modifie_le FROM src.resumes"))
        {
            var personne = Mappe(personneMap, rs[0]);
            if (personne is null) continue;
            var existe = Lignes(db, "SELECT texte FROM main.resumes WHERE personne_id = @p", ("@p", personne.Value));
            if (existe.Count == 0)
            {
                Exec(db, "INSERT INTO main.resumes (personne_id, texte, manuel, modifie_le) VALUES (@p, @t, @m, @d)",
                    ("@p", personne.Value), ("@t", T(rs[1])), ("@m", N(rs[2])), ("@d", T(rs[3])));
                r.Ajout("résumés");
            }
            else if (T(existe[0][0]) == T(rs[1])) r.Doublon("résumés");
            else r.Conflits.Add("résumé d'une personne : texte différent. Le PC cible garde le sien.");
        }
        foreach (var rm in Lignes(db, "SELECT personne_id, mode, texte, verrouille, modifie_le FROM src.resumes_modes"))
        {
            var personne = Mappe(personneMap, rm[0]);
            if (personne is null) continue;
            var existe = Lignes(db, "SELECT texte FROM main.resumes_modes WHERE personne_id = @p AND mode = @m", ("@p", personne.Value), ("@m", T(rm[1])));
            if (existe.Count == 0)
            {
                Exec(db, "INSERT INTO main.resumes_modes (personne_id, mode, texte, verrouille, modifie_le) VALUES (@p, @m, @t, @v, @d)",
                    ("@p", personne.Value), ("@m", T(rm[1])), ("@t", T(rm[2])), ("@v", N(rm[3])), ("@d", T(rm[4])));
                r.Ajout("résumés par mode");
            }
            else if (T(existe[0][0]) == T(rm[2])) r.Doublon("résumés par mode");
            else r.Conflits.Add($"résumé {T(rm[1])} d'une personne : texte différent. Le PC cible garde le sien.");
        }
        foreach (var ra in Lignes(db, "SELECT personne_id, texte, motif, cree_le, mode FROM src.resumes_archive"))
        {
            var personne = Mappe(personneMap, ra[0]);
            if (personne is null) continue;
            var dejaLa = Lignes(db, "SELECT COUNT(*) FROM main.resumes_archive WHERE personne_id = @p AND texte = @t AND motif = @m AND cree_le = @c AND mode = @mo",
                ("@p", personne.Value), ("@t", T(ra[1])), ("@m", T(ra[2])), ("@c", T(ra[3])), ("@mo", T(ra[4])));
            if (N(dejaLa[0][0]) > 0) { r.Doublon("résumés archivés"); continue; }
            Exec(db, "INSERT INTO main.resumes_archive (personne_id, texte, motif, cree_le, mode) VALUES (@p, @t, @m, @c, @mo)",
                ("@p", personne.Value), ("@t", T(ra[1])), ("@m", T(ra[2])), ("@c", T(ra[3])), ("@mo", T(ra[4])));
            r.Ajout("résumés archivés");
        }

        // 9. Fournisseurs IA, réglages et comptes : ajoutés seulement s'ils sont absents. Sinon, conflit signalé.
        r.Ajout("fournisseurs IA", Exec(db,
            "INSERT OR IGNORE INTO main.fournisseurs_ia (nom, type, adresse, modele, variable_cle, temperature, longueur_max, reflexion_desactivee, parametres, maj) " +
            "SELECT nom, type, adresse, modele, variable_cle, temperature, longueur_max, reflexion_desactivee, parametres, maj FROM src.fournisseurs_ia"));
        r.Ajout("réglages", Exec(db, "INSERT OR IGNORE INTO main.reglages (portee, cle, valeur) SELECT portee, cle, valeur FROM src.reglages"));
        r.Ajout("comptes des bots", Exec(db, "INSERT OR IGNORE INTO main.comptes_bots (bot, compte, maj) SELECT bot, compte, maj FROM src.comptes_bots"));
        var confFourn = N(Scalaire(db, "SELECT COUNT(*) FROM src.fournisseurs_ia s JOIN main.fournisseurs_ia m ON m.nom = s.nom WHERE m.adresse IS NOT s.adresse OR m.modele IS NOT s.modele"));
        if (confFourn > 0) r.Conflits.Add($"{confFourn} fournisseur(s) IA avec adresse ou modèle différent. Le PC cible garde ses réglages.");
        var confReg = N(Scalaire(db, "SELECT COUNT(*) FROM src.reglages s JOIN main.reglages m ON m.portee = s.portee AND m.cle = s.cle WHERE m.valeur IS NOT s.valeur"));
        if (confReg > 0) r.Conflits.Add($"{confReg} réglage(s) avec une valeur différente. Le PC cible garde ses valeurs.");
        var confCompte = N(Scalaire(db, "SELECT COUNT(*) FROM src.comptes_bots s JOIN main.comptes_bots m ON m.bot = s.bot WHERE m.compte IS NOT s.compte"));
        if (confCompte > 0) r.Conflits.Add($"{confCompte} compte(s) de bot différent(s). Le PC cible garde les siens.");
    }

    /// <summary>Complète un champ vide du PC cible ; si les deux ont une valeur différente, c'est un conflit signalé.</summary>
    private static void Complete(SqliteConnection db, Rapport r, long personne, string champ, string? source, string libelle)
    {
        if (string.IsNullOrEmpty(source)) return;
        var cible = T(Scalaire(db, $"SELECT {champ} FROM main.personnes WHERE id = @i", ("@i", personne))) ?? "";
        if (cible == source) return;
        if (cible.Length == 0)
        {
            Exec(db, $"UPDATE main.personnes SET {champ} = @v WHERE id = @i", ("@v", source), ("@i", personne));
            r.Ajout("champs de personnes complétés");
            return;
        }
        r.Conflits.Add($"{libelle} : champ « {champ} » différent. Le PC cible garde sa valeur.");
    }

    /// <summary>Lecture seule : nombre de messages et d'échanges par bot et par mode, personnes, notes, fiches.</summary>
    private static string Compte(SqliteConnection db)
    {
        var sb = new StringBuilder();
        foreach (var b in Lignes(db, "SELECT id, nom FROM bots ORDER BY nom"))
        {
            sb.AppendLine(T(b[1]) + " : messages " + ParMode(db, "messages", N(b[0])) + " ; échanges " + ParMode(db, "echanges", N(b[0])) + ".");
        }
        sb.AppendLine("Personnes : " + N(Scalaire(db, "SELECT COUNT(*) FROM personnes")) +
                      ", notes : " + N(Scalaire(db, "SELECT COUNT(*) FROM notes")) +
                      ", fiches : " + N(Scalaire(db, "SELECT COUNT(*) FROM fiches")) + ".");
        return sb.ToString();
    }

    private static string ParMode(SqliteConnection db, string table, long botId)
    {
        var parts = Lignes(db, $"SELECT mode, COUNT(*) FROM {table} WHERE bot_id = @b GROUP BY mode ORDER BY mode", ("@b", botId))
            .Select(l => T(l[0]) + " " + N(l[1]));
        var s = string.Join(", ", parts);
        return s.Length == 0 ? "aucun" : s;
    }

    private static string Extrait(string? texte)
    {
        var t = texte ?? "";
        return t.Length <= 60 ? t : t[..60] + "…";
    }

    private static long? Mappe(Dictionary<long, long> m, object? id) =>
        id is null or DBNull ? null : m.TryGetValue(N(id), out var v) ? (long?)v : null;

    private static List<object?[]> Lignes(SqliteConnection db, string sql, params (string nom, object? valeur)[] p)
    {
        var res = new List<object?[]>();
        using var c = BaseBots.Cmd(db, sql, Valeurs(p));
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            var ligne = new object?[r.FieldCount];
            for (var i = 0; i < r.FieldCount; i++) ligne[i] = r.IsDBNull(i) ? null : r.GetValue(i);
            res.Add(ligne);
        }
        return res;
    }

    private static object? Scalaire(SqliteConnection db, string sql, params (string nom, object? valeur)[] p)
    {
        using var c = BaseBots.Cmd(db, sql, Valeurs(p));
        return c.ExecuteScalar();
    }

    private static int Exec(SqliteConnection db, string sql, params (string nom, object? valeur)[] p)
    {
        using var c = BaseBots.Cmd(db, sql, Valeurs(p));
        return c.ExecuteNonQuery();
    }

    private static (string nom, object valeur)[] Valeurs((string nom, object? valeur)[] p) =>
        p.Select(x => (x.nom, x.valeur ?? DBNull.Value)).ToArray();

    private static long Dernier(SqliteConnection db) => N(Scalaire(db, "SELECT last_insert_rowid()"));

    private static string? T(object? o) => o is null or DBNull ? null : o.ToString();

    private static long N(object? o) => o is null or DBNull ? 0 : Convert.ToInt64(o);
}
