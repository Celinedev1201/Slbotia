using Microsoft.Data.Sqlite;

namespace SLBot.Memory;

/// <summary>
/// Accusé de réception des changements d'IA. Le bot écrit ici ce qu'il a réellement appliqué (ou l'erreur exacte).
/// Le panneau n'affiche « appliqué à chaud » que si la version de l'accusé correspond à celle qu'il a écrite.
/// </summary>
public static class ApplicationIa
{
    private const string Schema = """
CREATE TABLE IF NOT EXISTS application_ia (
    bot          TEXT PRIMARY KEY,
    version      TEXT NOT NULL,
    fournisseur  TEXT NOT NULL,
    modele       TEXT NOT NULL,
    applique_le  TEXT NOT NULL,
    erreur       TEXT NOT NULL
);
""";

    public sealed record Accuse(string Version, string Fournisseur, string Modele, string AppliqueLe, string Erreur);

    /// <summary>Le bot a rechargé sa config IA avec succès : on enregistre ce qui est réellement appliqué.</summary>
    public static void Confirmer(string dossierBot, string fournisseur, string modele)
    {
        try { Ecrire(dossierBot, LireVersion(dossierBot), fournisseur, modele, ""); }
        catch (Exception ex) { SLBot.Util.Log.Error("Accusé d'IA non écrit : " + ex.Message); }
    }

    /// <summary>Le bot n'a pas pu appliquer le choix : l'erreur exacte est enregistrée pour le panneau.</summary>
    public static void Echec(string dossierBot, string erreur)
    {
        try { Ecrire(dossierBot, LireVersion(dossierBot), "", "", erreur); }
        catch (Exception ex) { SLBot.Util.Log.Error("Accusé d'IA non écrit : " + ex.Message); }
    }

    /// <summary>Accusé du bot pour le panneau, ou null si le bot n'en a encore écrit aucun.</summary>
    public static Accuse? Lire(string dossierBot)
    {
        using var db = Ouvrir(dossierBot);
        using var c = BaseBots.Cmd(db, "SELECT version, fournisseur, modele, applique_le, erreur FROM application_ia WHERE bot = @b",
            ("@b", BaseBots.NomBot(dossierBot)));
        using var r = c.ExecuteReader();
        return r.Read() ? new Accuse(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4)) : null;
    }

    /// <summary>Version demandée par le panneau (réglage commun « ia.version »), sans guillemets.</summary>
    private static string LireVersion(string dossierBot)
    {
        using var db = Ouvrir(dossierBot);
        using var c = BaseBots.Cmd(db, "SELECT valeur FROM reglages WHERE portee = 'commun' AND cle = 'ia.version'");
        return (c.ExecuteScalar() as string ?? "").Trim('"');
    }

    private static void Ecrire(string dossierBot, string version, string fournisseur, string modele, string erreur)
    {
        using var db = Ouvrir(dossierBot);
        using var c = BaseBots.Cmd(db,
            "INSERT INTO application_ia (bot, version, fournisseur, modele, applique_le, erreur) VALUES (@b, @v, @f, @m, @d, @e) " +
            "ON CONFLICT(bot) DO UPDATE SET version = excluded.version, fournisseur = excluded.fournisseur, modele = excluded.modele, applique_le = excluded.applique_le, erreur = excluded.erreur",
            ("@b", BaseBots.NomBot(dossierBot)), ("@v", version), ("@f", fournisseur), ("@m", modele),
            ("@d", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")), ("@e", erreur));
        c.ExecuteNonQuery();
    }

    private static SqliteConnection Ouvrir(string dossierBot)
    {
        var db = BaseBots.Ouvrir(BaseBots.Chemin(dossierBot));
        BaseBots.Executer(db, Schema);
        return db;
    }
}
