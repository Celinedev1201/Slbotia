using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace SLBot.Memory;

/// <summary>
/// Export et import des clés IA et mots de passe dans un fichier chiffré à part.
/// Le fichier est chiffré avec le mot de passe maître (clé dérivée PBKDF2 + AES-GCM, sel propre au fichier).
/// Il n'est jamais inclus dans la sauvegarde automatique. Aucune valeur n'est affichée ni journalisée.
/// </summary>
public static class ExportCles
{
    public const string Format = "slbot-cles-v1";
    public const string Extension = ".slbot-cles";

    public sealed record Resultat(bool Ok, string Message);

    public static Resultat Exporter(SqliteConnection db, string motDePasse, string dossier)
    {
        Coffre coffre;
        try { coffre = Coffre.Deverrouiller(db, motDePasse); }
        catch (UnauthorizedAccessException) { return new Resultat(false, "Mot de passe maître incorrect. Rien n'a été exporté."); }
        catch (ArgumentException ex) { return new Resultat(false, ex.Message); }

        var secrets = new JsonArray();
        using (var c = BaseBots.Cmd(db, "SELECT nom, valeur_chiffree FROM secrets ORDER BY nom"))
        using (var r = c.ExecuteReader())
            while (r.Read())
                secrets.Add(new JsonObject { ["nom"] = r.GetString(0), ["valeur"] = coffre.Dechiffrer(r.GetString(1)) });

        var clair = Encoding.UTF8.GetBytes(new JsonObject
        {
            ["cree_le"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            ["secrets"] = secrets,
        }.ToJsonString());

        var sel = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var donnees = new byte[clair.Length];
        using (var cle = new AesGcm(Derive(motDePasse, sel), 16))
            cle.Encrypt(nonce, clair, donnees, tag);
        CryptographicOperations.ZeroMemory(clair);

        Directory.CreateDirectory(dossier);
        var fichier = Path.Combine(dossier, $"cles-{DateTime.Now:yyyy-MM-dd-HHmmss}{Extension}");
        var contenu = new JsonObject
        {
            ["format"] = Format,
            ["iterations"] = Coffre.IterationsPbkdf2,
            ["sel"] = Convert.ToBase64String(sel),
            ["nonce"] = Convert.ToBase64String(nonce),
            ["tag"] = Convert.ToBase64String(tag),
            ["donnees"] = Convert.ToBase64String(donnees),
        };
        File.WriteAllText(fichier, contenu.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        return new Resultat(true,
            $"Export réussi : {secrets.Count} clé(s) ou mot(s) de passe chiffrés.\n" +
            $"Fichier : {fichier}\n" +
            "Rien n'est affiché en clair. Ce fichier n'est pas inclus dans la sauvegarde automatique.");
    }

    /// <summary>Importe un fichier d'export. Sauvegarde automatique avant. Aucune clé existante n'est remplacée.</summary>
    public static Resultat Importer(SqliteConnection db, string chemin, string motDePasse, string dossierSauvegarde)
    {
        if (string.IsNullOrWhiteSpace(chemin) || !File.Exists(chemin))
            return new Resultat(false, "Fichier introuvable : " + chemin + ". Rien n'a été importé.");

        JsonNode? racine;
        try { racine = JsonNode.Parse(File.ReadAllText(chemin)); }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException) { return new Resultat(false, "Fichier illisible : " + ex.Message); }
        if (racine?["format"]?.GetValue<string>() != Format)
            return new Resultat(false, "Ce fichier n'est pas un export de clés SLBot. Rien n'a été importé.");

        byte[] clair;
        try
        {
            var sel = Convert.FromBase64String(racine["sel"]!.GetValue<string>());
            var nonce = Convert.FromBase64String(racine["nonce"]!.GetValue<string>());
            var tag = Convert.FromBase64String(racine["tag"]!.GetValue<string>());
            var donnees = Convert.FromBase64String(racine["donnees"]!.GetValue<string>());
            clair = new byte[donnees.Length];
            using var cle = new AesGcm(Derive(motDePasse, sel), 16);
            cle.Decrypt(nonce, donnees, tag, clair);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or NullReferenceException or InvalidOperationException)
        {
            return new Resultat(false, "Mot de passe maître incorrect, ou fichier altéré. Rien n'a été importé.");
        }

        Coffre coffre;
        try { coffre = Coffre.Deverrouiller(db, motDePasse); }
        catch (UnauthorizedAccessException) { return new Resultat(false, "Ce mot de passe ne correspond pas à la base ouverte. Rien n'a été importé."); }

        var sauvegarde = Sauvegarde.Creer(db, dossierSauvegarde, "avant-import");
        if (!sauvegarde.Ok) return new Resultat(false, "Sauvegarde préalable impossible, import annulé. " + sauvegarde.Message);

        var entrees = JsonNode.Parse(Encoding.UTF8.GetString(clair))!["secrets"]!.AsArray();
        var ajoutes = 0; var identiques = 0; var conflits = new List<string>();
        BaseBots.Executer(db, "BEGIN IMMEDIATE");
        try
        {
            foreach (var e in entrees)
            {
                var nom = e!["nom"]!.GetValue<string>();
                var valeur = e["valeur"]!.GetValue<string>();
                string? existant;
                using (var lire = BaseBots.Cmd(db, "SELECT valeur_chiffree FROM secrets WHERE nom = @n", ("@n", nom)))
                    existant = lire.ExecuteScalar() as string;
                if (existant is null)
                {
                    using var ins = BaseBots.Cmd(db,
                        "INSERT INTO secrets (nom, valeur_chiffree, maj) VALUES (@n, @v, @m)",
                        ("@n", nom), ("@v", coffre.Chiffrer(valeur)), ("@m", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
                    ins.ExecuteNonQuery();
                    ajoutes++;
                }
                else if (coffre.Dechiffrer(existant) == valeur) identiques++;
                else conflits.Add(nom);
            }
            BaseBots.Executer(db, "COMMIT");
        }
        catch (Exception)
        {
            BaseBots.Executer(db, "ROLLBACK");
            throw;
        }
        CryptographicOperations.ZeroMemory(clair);

        var msg = $"Import terminé : {ajoutes} ajouté(s), {identiques} déjà identique(s).\n" +
                  $"Sauvegarde préalable : {sauvegarde.Message.Split('\n')[0]} (voir le journal).";
        if (conflits.Count > 0)
            msg += $"\n{conflits.Count} valeur(s) différente(s) de celles de la base : non remplacées. Noms : {string.Join(", ", conflits)}.";
        return new Resultat(true, msg);
    }

    private static byte[] Derive(string motDePasse, byte[] sel) =>
        Rfc2898DeriveBytes.Pbkdf2(motDePasse, sel, Coffre.IterationsPbkdf2, HashAlgorithmName.SHA256, 32);
}
