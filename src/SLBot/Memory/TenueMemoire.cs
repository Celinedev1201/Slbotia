using Microsoft.Data.Sqlite;

namespace SLBot.Memory;

/// <summary>
/// Dernière tenue portée par chaque bot, dans la base partagée : dossier (chemin exact), nom exact,
/// et nombre de pièces du dossier au moment de la mise en tenue. Ce nombre sert à refuser une restauration
/// faite sur une liste d'inventaire incomplète. -1 = tenue mémorisée avant cette règle (inconnue).
/// </summary>
public static class TenueMemoire
{
    private const string Schema = """
CREATE TABLE IF NOT EXISTS tenues_portees (
    bot      TEXT PRIMARY KEY,
    dossier  TEXT NOT NULL,
    nom      TEXT NOT NULL,
    maj      TEXT NOT NULL
);
""";

    public sealed record Tenue(string Dossier, string Nom, string Maj, long NbElements);

    public static void Enregistrer(string dossierBot, string dossier, string nom, long nbElements)
    {
        using var db = Ouvrir(dossierBot);
        using var c = BaseBots.Cmd(db,
            "INSERT INTO tenues_portees (bot, dossier, nom, maj, nb_elements) VALUES (@b, @d, @n, @m, @e) " +
            "ON CONFLICT(bot) DO UPDATE SET dossier = excluded.dossier, nom = excluded.nom, maj = excluded.maj, nb_elements = excluded.nb_elements",
            ("@b", BaseBots.NomBot(dossierBot)), ("@d", dossier), ("@n", nom),
            ("@m", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")), ("@e", nbElements));
        c.ExecuteNonQuery();
    }

    public static Tenue? Lire(string dossierBot)
    {
        using var db = Ouvrir(dossierBot);
        using var c = BaseBots.Cmd(db, "SELECT dossier, nom, maj, nb_elements FROM tenues_portees WHERE bot = @b",
            ("@b", BaseBots.NomBot(dossierBot)));
        using var r = c.ExecuteReader();
        return r.Read() ? new Tenue(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(3)) : null;
    }

    /// <summary>Crée la table si besoin et ajoute la colonne du nombre de pièces aux bases plus anciennes.</summary>
    private static SqliteConnection Ouvrir(string dossierBot)
    {
        var db = BaseBots.Ouvrir(BaseBots.Chemin(dossierBot));
        BaseBots.Executer(db, Schema);
        using var v = BaseBots.Cmd(db, "SELECT COUNT(*) FROM pragma_table_info('tenues_portees') WHERE name = 'nb_elements'");
        if ((long)v.ExecuteScalar()! == 0)
            BaseBots.Executer(db, "ALTER TABLE tenues_portees ADD COLUMN nb_elements INTEGER NOT NULL DEFAULT -1");
        return db;
    }
}
