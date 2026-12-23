using SLBot.Util;

namespace SLBot.Ai;

/// <summary>
/// Garde-fou pour les personnages enfants (personnage_mineur = true).
/// La consigne système l'interdit déjà ; ce filtre est une seconde barrière
/// indépendante du modèle : si un message entrant ou une réponse contient
/// du vocabulaire sexuel, le bot ne passe pas par l'IA / n'envoie pas la réponse.
/// </summary>
public static class SafetyFilter
{
    private static readonly string[] SexualTerms =
    {
        // français
        "sexe", "sexuel", "sexuelle", "baiser", "baise", "nique", "niquer", "suce", "sucer", "fellation",
        "branler", "branlette", "bite", "queue", "chatte", "seins", "nichons", "nue", "nu", "a poil", "orgasme",
        "jouir", "ejaculer", "sodomie", "porno", "excite", "excitee", "caresse intime", "lit avec moi",
        "coucher avec", "faire l'amour", "embrasse moi", "bisou sur la bouche", "amoureux de toi", "amoureuse de toi",
        // anglais
        "sex", "sexy", "fuck", "suck", "blowjob", "dick", "cock", "pussy", "boobs", "tits", "naked", "nude",
        "orgasm", "cum", "horny", "porn", "make love", "kiss me", "strip",
    };

    public static bool ContainsSexualContent(string text)
    {
        foreach (var term in SexualTerms)
            if (TextTools.MentionsName(text, term))
                return true;
        return false;
    }

    public const string Deflection = "Je ne parle pas de ça. On parle d'autre chose ?";
}
