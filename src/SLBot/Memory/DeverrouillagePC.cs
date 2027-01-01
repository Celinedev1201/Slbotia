using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace SLBot.Memory;

/// <summary>
/// « Ne plus demander sur ce PC » : facultatif, désactivé par défaut, Windows seulement.
/// Garde la clé du coffre (jamais le mot de passe maître), chiffrée par Windows pour le compte de l'utilisateur sur ce PC (DPAPI).
/// Le fichier est rangé hors du projet (dossier local du compte Windows) : ni base, ni sauvegarde, ni Git ne le contiennent.
/// Après 30 jours la clé est effacée ; seul le choix reste, et il reprend quand le mot de passe maître est retapé.
/// </summary>
public static class DeverrouillagePC
{
    public const int Jours = 30;

    public static bool Disponible => OperatingSystem.IsWindows();

    /// <summary>« Existe » : l'option a été choisie. « Cle » et « Expire » : seulement si le déverrouillage est encore valable.</summary>
    public sealed record Etat(bool Existe, byte[]? Cle, DateTime? Expire);

    private static readonly Etat Absent = new(false, null, null);

    /// <summary>Un fichier par base : son nom vient du sel du coffre, qui n'est pas secret.</summary>
    private static string Fichier(byte[] sel) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SLBot",
        "deverrouillage-" + Convert.ToHexString(SHA256.HashData(sel))[..16].ToLowerInvariant() + ".bin");

    public static void Enregistrer(byte[] sel, byte[] cle, DateTime saisiLe) => Ecrire(sel, cle, saisiLe);

    public static void Oublier(byte[] sel)
    {
        if (Disponible && File.Exists(Fichier(sel))) File.Delete(Fichier(sel));
    }

    /// <summary>Lit le déverrouillage de ce PC. Expiré : efface la clé et garde seulement le choix.</summary>
    public static Etat Lire(byte[] sel, DateTime maintenant)
    {
        if (!Disponible || !File.Exists(Fichier(sel))) return Absent;
        byte[]? clair = null;
        try
        {
            clair = Ouvrir(File.ReadAllBytes(Fichier(sel)), sel);
            var o = JsonNode.Parse(clair)!;
            if (o["cle"]?.GetValue<string>() is not { Length: > 0 } cle) return new Etat(true, null, null);
            var saisi = DateTime.Parse(o["saisi_le"]!.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            var expire = saisi.AddDays(Jours);
            // Horloge reculée avant la saisie : traité comme expiré.
            if (maintenant < expire && maintenant >= saisi.AddDays(-1)) return new Etat(true, Convert.FromBase64String(cle), expire);
            Ecrire(sel, null, saisi);
            return new Etat(true, null, null);
        }
        // Fichier abîmé, d'un autre compte Windows ou d'un autre PC : sans valeur, le mot de passe est demandé.
        catch (Exception ex) when (ex is CryptographicException or System.Text.Json.JsonException or FormatException or InvalidOperationException
                                       or NullReferenceException or IOException or UnauthorizedAccessException)
        {
            return Absent;
        }
        finally { if (clair is not null) CryptographicOperations.ZeroMemory(clair); }
    }

    private static void Ecrire(byte[] sel, byte[]? cle, DateTime saisiLe)
    {
        var clair = Encoding.UTF8.GetBytes(new JsonObject
        {
            ["cle"] = cle is null ? "" : Convert.ToBase64String(cle),
            ["saisi_le"] = saisiLe.ToString("o", CultureInfo.InvariantCulture),
        }.ToJsonString());
        try
        {
            var fichier = Fichier(sel);
            Directory.CreateDirectory(Path.GetDirectoryName(fichier)!);
            File.WriteAllBytes(fichier, Proteger(clair, sel));
        }
        finally { CryptographicOperations.ZeroMemory(clair); }
    }

    private static byte[] Proteger(byte[] clair, byte[] sel) =>
        OperatingSystem.IsWindows() ? ProtectedData.Protect(clair, sel, DataProtectionScope.CurrentUser) : throw new PlatformNotSupportedException();

    private static byte[] Ouvrir(byte[] chiffre, byte[] sel) =>
        OperatingSystem.IsWindows() ? ProtectedData.Unprotect(chiffre, sel, DataProtectionScope.CurrentUser) : throw new PlatformNotSupportedException();
}
