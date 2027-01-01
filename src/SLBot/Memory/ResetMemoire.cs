using Microsoft.Data.Sqlite;

namespace SLBot.Memory;

/// <summary>
/// Réglages par bot, dans la table reglages (portée = nom du bot) :
/// reset.dossier et reset.objet (reset alpha optionnel),
/// tenue.echec (nom de la dernière tenue dont le changement a échoué ; absent = aucun échec).
/// Absent = non configuré. Rien n'est commun à tous les bots.
/// </summary>
public static class ResetMemoire
{
    public sealed record Reglage(string Dossier, string Objet);

    public static Reglage? Lire(string dossierBot)
    {
        using var db = BaseBots.Ouvrir(BaseBots.Chemin(dossierBot));
        var bot = BaseBots.NomBot(dossierBot);
        var dossier = Valeur(db, bot, "reset.dossier");
        var objet = Valeur(db, bot, "reset.objet");
        if (dossier is null && objet is null) return null;
        return new Reglage(dossier ?? "", objet ?? "");
    }

    public static string? LireValeur(string dossierBot, string cle)
    {
        using var db = BaseBots.Ouvrir(BaseBots.Chemin(dossierBot));
        return Valeur(db, BaseBots.NomBot(dossierBot), cle);
    }

    /// <summary>Écrit les réglages du bot ; une valeur vide supprime la clé (non configuré).</summary>
    public static void EnregistrerReglages(string dossierBot, IEnumerable<(string Cle, string Valeur)> reglages)
    {
        using var db = BaseBots.Ouvrir(BaseBots.Chemin(dossierBot));
        var bot = BaseBots.NomBot(dossierBot);
        foreach (var (cle, valeur) in reglages)
        {
            if (string.IsNullOrWhiteSpace(valeur))
            {
                using var d = BaseBots.Cmd(db, "DELETE FROM reglages WHERE portee = @p AND cle = @c", ("@p", bot), ("@c", cle));
                d.ExecuteNonQuery();
            }
            else Ecrire(db, bot, cle, valeur.Trim());
        }
    }

    public static string? LireEchec(string dossierBot) => LireValeur(dossierBot, "tenue.echec");

    public static void MarquerEchec(string dossierBot, string nomTenue)
    {
        using var db = BaseBots.Ouvrir(BaseBots.Chemin(dossierBot));
        Ecrire(db, BaseBots.NomBot(dossierBot), "tenue.echec", nomTenue);
    }

    public static void EffacerEchec(string dossierBot)
    {
        using var db = BaseBots.Ouvrir(BaseBots.Chemin(dossierBot));
        using var c = BaseBots.Cmd(db, "DELETE FROM reglages WHERE portee = @p AND cle = @c",
            ("@p", BaseBots.NomBot(dossierBot)), ("@c", "tenue.echec"));
        c.ExecuteNonQuery();
    }

    private static void Ecrire(SqliteConnection db, string bot, string cle, string texte)
    {
        using var c = BaseBots.Cmd(db,
            "INSERT INTO reglages (portee, cle, valeur) VALUES (@p, @c, @v) ON CONFLICT(portee, cle) DO UPDATE SET valeur = excluded.valeur",
            ("@p", bot), ("@c", cle), ("@v", System.Text.Json.JsonSerializer.Serialize(texte)));
        c.ExecuteNonQuery();
    }

    private static string? Valeur(SqliteConnection db, string bot, string cle)
    {
        using var c = BaseBots.Cmd(db, "SELECT valeur FROM reglages WHERE portee = @p AND cle = @c",
            ("@p", bot), ("@c", cle));
        var brut = c.ExecuteScalar() as string;
        if (brut is null) return null;
        var texte = System.Text.Json.JsonSerializer.Deserialize<string>(brut);
        return string.IsNullOrWhiteSpace(texte) ? null : texte.Trim();
    }
}
