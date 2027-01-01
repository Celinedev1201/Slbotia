using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace SLBot.Memory;

/// <summary>
/// Coffre des secrets (clés IA, mots de passe des comptes SL), chiffrés dans la base.
/// Clé dérivée du mot de passe maître (PBKDF2-SHA256), chiffrement AES-256-GCM.
/// Fonctionne pareil sous Windows et Linux : rien ne dépend du PC ni du compte système.
/// Le mot de passe maître n'est jamais stocké. Sans lui, les secrets sont irrécupérables.
/// Seule exception, facultative : la clé dérivée gardée par Windows sur ce PC (DeverrouillagePC).
/// </summary>
public sealed class Coffre
{
    public const int IterationsPbkdf2 = 600_000;
    public const int MinLongueurMotDePasse = 12;
    private const string Temoin = "slbot-coffre-ok";

    private readonly byte[] _cle; // 32 octets, en mémoire seulement pendant la session

    private Coffre(byte[] cle) => _cle = cle;

    public const string Schema = """
CREATE TABLE IF NOT EXISTS coffre (
    id          INTEGER PRIMARY KEY CHECK (id = 1),
    sel         TEXT NOT NULL,
    temoin      TEXT NOT NULL,
    cree_le     TEXT NOT NULL
);
""";

    /// <summary>
    /// Déverrouille le coffre. Première utilisation : crée le sel et le témoin.
    /// Ensuite : vérifie le mot de passe avec le témoin, sinon lève une exception.
    /// </summary>
    public static Coffre Deverrouiller(SqliteConnection db, string motDePasse)
    {
        if (motDePasse.Length < MinLongueurMotDePasse)
            throw new ArgumentException($"Le mot de passe maître doit faire au moins {MinLongueurMotDePasse} caractères.");

        using (var c = db.CreateCommand())
        {
            c.CommandText = Schema;
            c.ExecuteNonQuery();
        }

        string? sel = null, temoinChiffre = null;
        using (var lire = db.CreateCommand())
        {
            lire.CommandText = "SELECT sel, temoin FROM coffre WHERE id = 1";
            using var r = lire.ExecuteReader();
            if (r.Read()) { sel = r.GetString(0); temoinChiffre = r.GetString(1); }
        }

        if (sel is null)
        {
            var nouveauSel = RandomNumberGenerator.GetBytes(16);
            var cle = Derive(motDePasse, nouveauSel);
            var coffre = new Coffre(cle);
            var temoin = coffre.Chiffrer(Temoin);
            using var ecrire = db.CreateCommand();
            ecrire.CommandText = "INSERT INTO coffre (id, sel, temoin, cree_le) VALUES (1, @sel, @temoin, @quand)";
            ecrire.Parameters.AddWithValue("@sel", Convert.ToBase64String(nouveauSel));
            ecrire.Parameters.AddWithValue("@temoin", temoin);
            ecrire.Parameters.AddWithValue("@quand", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            ecrire.ExecuteNonQuery();
            return coffre;
        }

        var verifie = new Coffre(Derive(motDePasse, Convert.FromBase64String(sel)));
        try
        {
            if (verifie.Dechiffrer(temoinChiffre!) != Temoin) throw new CryptographicException();
        }
        catch (CryptographicException)
        {
            throw new UnauthorizedAccessException("Mot de passe maître incorrect.");
        }
        return verifie;
    }

    /// <summary>Ouvre le coffre avec sa clé (gardée sur ce PC, ou transmise par le panneau). Null si elle ne correspond pas à cette base.</summary>
    public static Coffre? OuvrirAvecCle(SqliteConnection db, byte[] cle)
    {
        using var c = db.CreateCommand();
        c.CommandText = "SELECT temoin FROM coffre WHERE id = 1";
        if (cle.Length != 32 || c.ExecuteScalar() is not string temoin) return null;
        var coffre = new Coffre(cle);
        try { return coffre.Dechiffrer(temoin) == Temoin ? coffre : null; }
        catch (CryptographicException) { return null; }
    }

    /// <summary>Sel du coffre (non secret). Null si la base n'a pas encore de coffre.</summary>
    public static byte[]? Sel(SqliteConnection db)
    {
        using var c = db.CreateCommand();
        c.CommandText = Schema + "SELECT sel FROM coffre WHERE id = 1";
        return c.ExecuteScalar() is string sel ? Convert.FromBase64String(sel) : null;
    }

    internal byte[] Cle => _cle;

    public string Chiffrer(string clair)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var octets = Encoding.UTF8.GetBytes(clair);
        var chiffre = new byte[octets.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(_cle, 16);
        aes.Encrypt(nonce, octets, chiffre, tag);
        // Format : nonce (12) + tag (16) + texte chiffré, en base64
        var tout = new byte[nonce.Length + tag.Length + chiffre.Length];
        Buffer.BlockCopy(nonce, 0, tout, 0, nonce.Length);
        Buffer.BlockCopy(tag, 0, tout, nonce.Length, tag.Length);
        Buffer.BlockCopy(chiffre, 0, tout, nonce.Length + tag.Length, chiffre.Length);
        return Convert.ToBase64String(tout);
    }

    public string Dechiffrer(string texte)
    {
        var tout = Convert.FromBase64String(texte);
        var nonce = tout[..12];
        var tag = tout[12..28];
        var chiffre = tout[28..];
        var clair = new byte[chiffre.Length];
        using var aes = new AesGcm(_cle, 16);
        aes.Decrypt(nonce, chiffre, tag, clair);
        return Encoding.UTF8.GetString(clair);
    }

    /// <summary>Affichage masqué : seulement la fin, jamais la valeur complète.</summary>
    public static string Masquer(string valeur) =>
        valeur.Length <= 4 ? "••••" : "••••" + valeur[^4..];

    private static byte[] Derive(string motDePasse, byte[] sel) =>
        Rfc2898DeriveBytes.Pbkdf2(motDePasse, sel, IterationsPbkdf2, HashAlgorithmName.SHA256, 32);
}
