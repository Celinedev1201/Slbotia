using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace SLBot.Memory;

/// <summary>
/// Sauvegardes de la base : copie cohérente (VACUUM INTO), contrôlée avant d'être comptée, avec manifeste et journal.
/// Conservation des copies automatiques : 7 quotidiennes, 4 hebdomadaires, 3 mensuelles ; la plus récente valide n'est jamais supprimée.
/// Une sauvegarde ne contient que des secrets chiffrés : aucune clé en clair n'y figure.
/// </summary>
public static class Sauvegarde
{
    public sealed record Resultat(bool Ok, string Message);

    public static string FichierBase(string racine) => Path.Combine(racine, "base", "slbot.db");

    public static string DossierParDefaut(string racine) => Path.GetFullPath(Path.Combine(racine, "..", "sauvegardes-slbot"));

    /// <summary>Dossier choisi dans l'administration (réglage sauvegarde.dossier), sinon le dossier par défaut.</summary>
    public static string DossierChoisi(SqliteConnection db, string racine)
    {
        var choisi = ValeurReglage(db, "sauvegarde.dossier");
        return string.IsNullOrWhiteSpace(choisi) ? DossierParDefaut(racine) : choisi.Trim();
    }

    /// <summary>Crée une sauvegarde datée. « type » : « manuelle » ou « auto ». La base source n'est pas modifiée.</summary>
    public static Resultat Creer(SqliteConnection db, string dossier, string type)
    {
        var date = DateTime.Now.ToString("yyyy-MM-dd-HHmmss");
        var fichier = Path.Combine(dossier, $"slbot-{date}.db");
        try
        {
            ConfigBase.Structure(db);
            Directory.CreateDirectory(dossier);
            if (File.Exists(fichier)) return Echec(db, fichier, type, "une sauvegarde existe déjà à cette seconde");
            using (var v = BaseBots.Cmd(db, "VACUUM INTO '" + fichier.Replace("'", "''") + "'"))
                v.ExecuteNonQuery();
            var verdict = Integrite(fichier);
            if (verdict != "ok")
            {
                File.Move(fichier, fichier + ".echec"); // copie défectueuse gardée à part : elle ne compte pas
                return Echec(db, fichier + ".echec", type, $"contrôle d'intégrité échoué ({verdict})");
            }
            var manifeste = Manifeste(db, date);
            var taille = new FileInfo(fichier).Length;
            File.WriteAllText(Path.ChangeExtension(fichier, ".manifeste.json"),
                manifeste.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            var resume = Resume(manifeste);
            Journaliser(db, fichier, taille, true, type, resume);
            return new Resultat(true,
                "Sauvegarde réussie\n" +
                $"Date : {DateTime.Now:yyyy-MM-dd HH:mm}\n" +
                $"Emplacement : {fichier}\n" +
                $"Taille : {taille / 1024} Ko\n" +
                resume);
        }
        catch (Exception ex)
        {
            Console.WriteLine("Sauvegarde : échec : " + ex);
            return Echec(db, fichier, type, ex.GetType().Name + " : " + ex.Message);
        }
    }

    /// <summary>Test de restauration en lecture seule sur la dernière copie valide. La base en service n'est pas touchée.</summary>
    public static string TesterDerniere(SqliteConnection db)
    {
        string chemin, quand;
        using (var c = BaseBots.Cmd(db, "SELECT chemin, fait_le FROM sauvegardes WHERE reussie = 1 AND supprimee = 0 ORDER BY id DESC LIMIT 1"))
        using (var r = c.ExecuteReader())
        {
            if (!r.Read()) return "Aucune sauvegarde valide à tester.";
            chemin = r.GetString(0);
            quand = r.GetString(1);
        }
        if (!File.Exists(chemin)) return "Test échoué : le fichier de la dernière sauvegarde est introuvable (" + chemin + ").";
        var verdict = Integrite(chemin);
        if (verdict != "ok") return "Test échoué : contrôle d'intégrité (" + verdict + ").";
        using var copie = new SqliteConnection($"Data Source={chemin};Mode=ReadOnly");
        copie.Open();
        using var bots = copie.CreateCommand();
        bots.CommandText = "SELECT COUNT(*) FROM bots";
        using var echanges = copie.CreateCommand();
        echanges.CommandText = "SELECT COUNT(*) FROM echanges";
        return $"Test réussi, en lecture seule (la base en service n'a pas été touchée) : sauvegarde du {quand}, intégrité ok, " +
               $"{bots.ExecuteScalar()} bots, {echanges.ExecuteScalar()} échanges.";
    }

    /// <summary>Conservation : 7 quotidiennes, 4 hebdomadaires, 3 mensuelles (copies automatiques seulement).</summary>
    public static int Conserver(SqliteConnection db)
    {
        var lignes = new List<(long Id, DateTime Quand, string Chemin)>();
        using (var c = BaseBots.Cmd(db, "SELECT id, fait_le, chemin FROM sauvegardes WHERE type = 'auto' AND reussie = 1 AND supprimee = 0 ORDER BY fait_le DESC"))
        using (var r = c.ExecuteReader())
            while (r.Read())
                lignes.Add((r.GetInt64(0), DateTime.ParseExact(r.GetString(1), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), r.GetString(2)));
        if (lignes.Count == 0) return 0;

        var garder = new HashSet<long>();
        foreach (var l in lignes.Take(7)) garder.Add(l.Id); // les 7 plus récentes (une par jour au plus)
        foreach (var g in lignes.GroupBy(l => ISOWeek.GetYear(l.Quand) * 100 + ISOWeek.GetWeekOfYear(l.Quand)).OrderByDescending(g => g.Key).Take(4))
            garder.Add(g.First().Id);                           // la plus récente de chacune des 4 dernières semaines
        foreach (var g in lignes.GroupBy(l => l.Quand.Year * 100 + l.Quand.Month).OrderByDescending(g => g.Key).Take(3))
            garder.Add(g.First().Id);                           // la plus récente de chacun des 3 derniers mois

        var supprimees = 0;
        foreach (var l in lignes.Where(l => !garder.Contains(l.Id)))
        {
            try
            {
                if (File.Exists(l.Chemin)) File.Delete(l.Chemin);
                var manifeste = Path.ChangeExtension(l.Chemin, ".manifeste.json");
                if (File.Exists(manifeste)) File.Delete(manifeste);
            }
            catch (IOException) { continue; }
            using var u = BaseBots.Cmd(db, "UPDATE sauvegardes SET supprimee = 1 WHERE id = @i", ("@i", l.Id));
            u.ExecuteNonQuery();
            supprimees++;
        }
        return supprimees;
    }

    /// <summary>Boucle du panneau : une sauvegarde automatique par jour, à l'heure choisie, si elle est activée. Ne bloque pas les bots.</summary>
    public static async Task PlanifierAsync(string racine)
    {
        while (true)
        {
            await Task.Delay(TimeSpan.FromMinutes(1));
            try
            {
                using var db = BaseBots.Ouvrir(FichierBase(racine));
                ConfigBase.Structure(db);
                if (ValeurReglage(db, "sauvegarde.auto") != "true") continue;
                var heure = ValeurReglage(db, "sauvegarde.heure") ?? "03:00";
                if (!TimeSpan.TryParse(heure, CultureInfo.InvariantCulture, out var h) || DateTime.Now.TimeOfDay < h) continue;
                using (var deja = BaseBots.Cmd(db, "SELECT COUNT(*) FROM sauvegardes WHERE type = 'auto' AND fait_le LIKE @j",
                           ("@j", DateTime.Now.ToString("yyyy-MM-dd") + "%")))
                    if ((long)deja.ExecuteScalar()! > 0) continue;
                var resultat = Creer(db, DossierChoisi(db, racine), "auto");
                Console.WriteLine("Sauvegarde automatique : " + (resultat.Ok ? "réussie." : resultat.Message));
                Conserver(db);
            }
            catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Console.WriteLine($"Sauvegarde automatique : échec ({ex.Message}). Les bots ne sont pas interrompus.");
            }
        }
    }

    // ---------- outils ----------

    private static Resultat Echec(SqliteConnection db, string chemin, string type, string raison)
    {
        try { Journaliser(db, chemin, 0, false, type, raison); }
        catch (SqliteException) { /* le journal lui-même est indisponible : le message suffit */ }
        return new Resultat(false, "Échec de la sauvegarde : " + raison);
    }

    private static void Journaliser(SqliteConnection db, string chemin, long taille, bool reussie, string type, string resume)
    {
        using var j = BaseBots.Cmd(db,
            "INSERT INTO sauvegardes (fait_le, chemin, taille, resume, reussie, type, supprimee) VALUES (@d, @c, @t, @r, @ok, @ty, 0)",
            ("@d", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")), ("@c", chemin), ("@t", taille),
            ("@r", resume), ("@ok", reussie ? 1 : 0), ("@ty", type));
        j.ExecuteNonQuery();
    }

    private static string Integrite(string fichier)
    {
        using var copie = new SqliteConnection($"Data Source={fichier};Mode=ReadOnly");
        copie.Open();
        using var c = copie.CreateCommand();
        c.CommandText = "PRAGMA integrity_check";
        return c.ExecuteScalar()?.ToString() ?? "";
    }

    private static JsonObject Manifeste(SqliteConnection db, string date)
    {
        var echanges = new JsonArray();
        using (var e = BaseBots.Cmd(db, "SELECT b.nom, e.mode, COUNT(*) FROM echanges e JOIN bots b ON b.id = e.bot_id GROUP BY b.nom, e.mode ORDER BY b.nom, e.mode"))
        using (var re = e.ExecuteReader())
            while (re.Read()) echanges.Add(new JsonObject { ["bot"] = re.GetString(0), ["mode"] = re.GetString(1), ["nombre"] = re.GetInt64(2) });
        var messages = new JsonArray();
        using (var m = BaseBots.Cmd(db, "SELECT b.nom, m.mode, COUNT(*) FROM messages m JOIN bots b ON b.id = m.bot_id GROUP BY b.nom, m.mode ORDER BY b.nom, m.mode"))
        using (var rm = m.ExecuteReader())
            while (rm.Read()) messages.Add(new JsonObject { ["bot"] = rm.GetString(0), ["mode"] = rm.GetString(1), ["nombre"] = rm.GetInt64(2) });
        using var nb = BaseBots.Cmd(db, "SELECT COUNT(*) FROM comptes_bots");
        return new JsonObject
        {
            ["date"] = date,
            ["comptes_bots"] = (long)nb.ExecuteScalar()!,
            ["echanges"] = echanges,
            ["messages"] = messages,
        };
    }

    private static string Resume(JsonObject manifeste)
    {
        var parties = new List<string>();
        foreach (JsonNode? e in (JsonArray)manifeste["echanges"]!)
            parties.Add($"{e!["bot"]!.GetValue<string>()} ({e["mode"]!.GetValue<string>()}) : {e["nombre"]!.GetValue<long>()} échanges");
        foreach (JsonNode? m in (JsonArray)manifeste["messages"]!)
            parties.Add($"{m!["bot"]!.GetValue<string>()} ({m["mode"]!.GetValue<string>()}) : {m["nombre"]!.GetValue<long>()} messages");
        return parties.Count == 0 ? "Aucun échange ni message enregistré." : "Par bot et par mode : " + string.Join(" ; ", parties) + ".";
    }

    private static string? ValeurReglage(SqliteConnection db, string cle)
    {
        using var c = BaseBots.Cmd(db, "SELECT valeur FROM reglages WHERE portee = 'commun' AND cle = @c", ("@c", cle));
        if (c.ExecuteScalar() is not string texte) return null;
        try
        {
            var noeud = JsonNode.Parse(texte);
            return noeud is JsonValue v && v.TryGetValue<string>(out var s) ? s : texte;
        }
        catch (JsonException)
        {
            return texte;
        }
    }
}
