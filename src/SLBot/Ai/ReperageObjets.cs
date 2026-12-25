using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SLBot.Ai;

/// <summary>
/// Repérage déterministe, sans IA : à partir du nom d'un objet, d'une tenue ou d'un vêtement,
/// dit ce que c'est (un canapé, un lit, la cuisine, une robe…). Mots-clés français et anglais,
/// insensibles à la casse et aux accents. Le résultat est donné à l'IA pour le RP ; l'IA ne décide pas du repérage.
/// Un nom qui ne correspond à rien n'est pas deviné.
/// </summary>
public static class ReperageObjets
{
    public enum Sorte { Inconnu, Meuble, Lieu, Vetement, Accessoire }

    public sealed record Repere(Sorte Sorte, string Libelle);

    // L'ordre compte : la première entrée qui correspond gagne. Les mots-clés sont sans accents, en minuscules.
    // Un mot-clé avec un espace (« salle de bain ») correspond à la phrase entière ; sinon à un mot entier (avec ou sans « s »).
    private static readonly (Sorte Sorte, string Libelle, string[] Mots)[] Table =
    {
        // Meubles où l'on s'assoit ou se couche
        (Sorte.Meuble, "un canapé", new[] { "sofa", "couch", "canape", "settee", "loveseat", "chesterfield", "divan" }),
        (Sorte.Meuble, "un lit", new[] { "bed", "lit", "matelas", "mattress", "futon" }),
        (Sorte.Meuble, "un fauteuil", new[] { "armchair", "fauteuil", "recliner" }),
        (Sorte.Meuble, "une chaise", new[] { "chair", "chaise" }),
        (Sorte.Meuble, "un tabouret", new[] { "stool", "tabouret" }),
        (Sorte.Meuble, "un pouf", new[] { "pouf", "bean bag", "beanbag" }),
        (Sorte.Meuble, "un banc", new[] { "bench", "banc" }),
        (Sorte.Meuble, "un hamac", new[] { "hammock", "hamac" }),
        (Sorte.Meuble, "une balançoire", new[] { "swing", "balancoire" }),
        (Sorte.Meuble, "une table", new[] { "table", "tables" }),
        (Sorte.Meuble, "un bureau", new[] { "desk", "bureau" }),
        (Sorte.Meuble, "une bibliothèque", new[] { "bookshelf", "bibliotheque", "library" }),
        (Sorte.Meuble, "un tapis", new[] { "rug", "carpet", "tapis" }),

        // Lieux
        (Sorte.Lieu, "la cuisine", new[] { "kitchen", "cuisine" }),
        (Sorte.Lieu, "la chambre", new[] { "bedroom", "chambre" }),
        (Sorte.Lieu, "la salle de bain", new[] { "bathroom", "salle de bain", "toilet", "toilettes", "wc" }),
        (Sorte.Lieu, "le salon", new[] { "salon", "livingroom", "lounge" }),
        (Sorte.Lieu, "un bar", new[] { "bar", "comptoir", "counter" }),
        (Sorte.Lieu, "la plage", new[] { "beach", "plage" }),
        (Sorte.Lieu, "la piscine", new[] { "pool", "piscine", "jacuzzi", "spa" }),
        (Sorte.Lieu, "le jardin", new[] { "garden", "jardin", "park", "parc" }),
        (Sorte.Lieu, "un café", new[] { "cafe", "coffee" }),
        (Sorte.Lieu, "un restaurant", new[] { "restaurant", "resto", "diner" }),
        (Sorte.Lieu, "la terrasse", new[] { "terrace", "terrasse", "patio" }),
        (Sorte.Lieu, "un véhicule", new[] { "car", "voiture", "vehicle", "vehicule", "moto" }),
        (Sorte.Lieu, "un bateau", new[] { "boat", "bateau", "yacht" }),

        // Vêtements
        (Sorte.Vetement, "une robe", new[] { "dress", "robe" }),
        (Sorte.Vetement, "une jupe", new[] { "skirt", "jupe" }),
        (Sorte.Vetement, "un pantalon", new[] { "pantalon", "pants", "jeans", "jean", "trousers" }),
        (Sorte.Vetement, "un short", new[] { "shorts", "short" }),
        (Sorte.Vetement, "un haut", new[] { "shirt", "chemise", "top", "tshirt", "t shirt", "pull", "sweat", "hoodie", "sweater" }),
        (Sorte.Vetement, "une veste", new[] { "jacket", "veste", "manteau", "coat", "blouson" }),
        (Sorte.Vetement, "des chaussures", new[] { "shoes", "chaussures", "boots", "bottes", "sneakers", "baskets", "heels", "talons", "sandales", "sandals" }),
        (Sorte.Vetement, "un costume", new[] { "suit", "costume", "uniform", "uniforme", "smoking", "tuxedo" }),
        (Sorte.Vetement, "un maillot de bain", new[] { "swimsuit", "bikini", "maillot" }),
        (Sorte.Vetement, "des sous-vêtements", new[] { "underwear", "lingerie", "sous vetements" }),
        (Sorte.Vetement, "un chapeau", new[] { "hat", "chapeau", "casquette", "cap" }),
        (Sorte.Vetement, "des lunettes", new[] { "glasses", "lunettes", "sunglasses" }),
        (Sorte.Vetement, "des bijoux", new[] { "necklace", "collier", "bracelet", "bijou", "bijoux" }),
        (Sorte.Vetement, "une tenue", new[] { "tenue", "outfit", "look" }),

        // Accessoires
        (Sorte.Accessoire, "un sac", new[] { "bag", "sac", "sacoche" }),
    };

    /// <summary>Dit ce qu'est un nom (objet, tenue, vêtement). Sorte.Inconnu si rien ne correspond.</summary>
    public static Repere Reconnaitre(string nom)
    {
        var texte = Normaliser(nom);
        if (texte.Trim().Length == 0) return new Repere(Sorte.Inconnu, "");
        foreach (var (sorte, libelle, mots) in Table)
        {
            foreach (var mot in mots)
            {
                if (mot.Contains(' '))
                {
                    if (texte.Contains($" {mot} ")) return new Repere(sorte, libelle);
                }
                else if (texte.Contains($" {mot} ") || texte.Contains($" {mot}s "))
                {
                    return new Repere(sorte, libelle);
                }
            }
        }
        return new Repere(Sorte.Inconnu, "");
    }

    /// <summary>Une ligne lisible : « sofa » : un canapé. Un nom non reconnu le dit, sans deviner.</summary>
    public static string Decrire(string nom)
    {
        var repere = Reconnaitre(nom);
        return repere.Sorte == Sorte.Inconnu
            ? $"« {nom} » (nom non reconnu)"
            : $"« {nom} » : {repere.Libelle}";
    }

    /// <summary>
    /// Lignes de contexte pour l'IA : sur quoi le bot est assis, et ce qu'il porte.
    /// Liste vide si rien à dire.
    /// </summary>
    public static List<string> Lignes(bool assis, string? nomAssis, IReadOnlyList<string> portes)
    {
        var lignes = new List<string>();
        if (assis)
        {
            lignes.Add(string.IsNullOrWhiteSpace(nomAssis)
                ? "- Tu es assis(e) sur un objet dont le nom est inconnu : ne devine pas ce que c'est."
                : $"- Tu es assis(e) sur {Decrire(nomAssis)}.");
        }
        if (portes.Count > 0)
        {
            var morceaux = portes.Take(15).Where(p => !string.IsNullOrWhiteSpace(p)).Select(Decrire);
            lignes.Add("- Tu portes : " + string.Join(" ; ", morceaux) + ".");
        }
        return lignes;
    }

    // Minuscules, sans accents, ponctuation remplacée par des espaces, entouré d'espaces pour une recherche par mot entier.
    private static string Normaliser(string s)
    {
        var decompose = (s ?? "").Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decompose.Length + 2);
        sb.Append(' ');
        foreach (var c in decompose)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        }
        sb.Append(' ');
        return Regex.Replace(sb.ToString(), " +", " ");
    }
}
