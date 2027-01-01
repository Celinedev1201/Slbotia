using LibreMetaverse;
using SLBot.Util;

namespace SLBot.Sl;

/// <summary>
/// L$ du bot, pour le HUD : lecture du solde et envoi au propriétaire.
/// Les réponses partent sur un canal, une ligne « [argent] … », comme « !statut @canal ».
/// Noms d'API LibreMetaverse à vérifier à la compilation : Self.RequestBalance, Self.Balance, Self.GiveMoney.
/// Non compilé ni testé en jeu.
/// </summary>
public static class Argent
{
    private static readonly TimeSpan Attente = TimeSpan.FromSeconds(1.5);

    public static async Task<string> SoldeAsync(SlSession session, CancellationToken ct)
    {
        var client = session.Client;
        if (!client.Network.Connected) return "[argent] erreur|Le bot n'est pas connecté.";
        var solde = await LireSoldeAsync(client, ct);
        return $"[argent] solde|{solde}";
    }

    public static async Task<string> EnvoyerAsync(SlSession session, int montant, CancellationToken ct)
    {
        var client = session.Client;
        if (montant <= 0) return "[argent] erreur|Montant invalide.";
        if (!client.Network.Connected) return "[argent] erreur|Le bot n'est pas connecté.";

        var solde = await LireSoldeAsync(client, ct);
        if (montant > solde) return $"[argent] pasassez|{solde}";

        // Destinataire unique : le propriétaire. Jamais un autre UUID.
        client.Self.GiveMoney(session.OwnerId, montant, "HUD", MoneyTransactionType.Gift, TransactionFlags.None);
        Log.Info($"L$ : {montant} envoyés au propriétaire.");

        var apres = await LireSoldeAsync(client, ct);
        return $"[argent] envoye|{montant}|{apres}";
    }

    private static async Task<int> LireSoldeAsync(GridClient client, CancellationToken ct)
    {
        client.Self.RequestBalance();
        await Task.Delay(Attente, ct);
        return client.Self.Balance;
    }
}
