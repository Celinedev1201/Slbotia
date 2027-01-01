using LibreMetaverse;

namespace SLBot.Sl;

/// <summary>Une boîte de dialogue reçue d'un objet (ScriptDialog), gardée pour que le propriétaire puisse répondre.</summary>
public sealed record DialogueObjet(
    int Id,
    DateTime Recu,
    int Canal,
    UUID ObjetId,
    string Objet,
    string Proprietaire,
    string Texte,
    IReadOnlyList<string> Boutons);

/// <summary>
/// Dialogues en attente de réponse. Cinq au plus, expirés après cinq minutes.
/// Le bot ne répond jamais seul : seule la commande « !dialogue » du propriétaire envoie une réponse.
/// </summary>
public sealed class DialoguesObjet
{
    private static readonly TimeSpan Duree = TimeSpan.FromMinutes(5);
    private const int Maximum = 5;
    private readonly List<DialogueObjet> _liste = new();
    private readonly object _verrou = new();
    private int _suivant = 1;

    public DialogueObjet Ajouter(int canal, UUID objet, string nomObjet, string proprietaire, string texte, IReadOnlyList<string> boutons)
    {
        lock (_verrou)
        {
            var d = new DialogueObjet(_suivant++, DateTime.UtcNow, canal, objet, nomObjet, proprietaire, texte, boutons);
            _liste.Add(d);
            Purger();
            while (_liste.Count > Maximum) _liste.RemoveAt(0);
            return d;
        }
    }

    public DialogueObjet? Trouver(int id)
    {
        lock (_verrou)
        {
            Purger();
            return _liste.FirstOrDefault(d => d.Id == id);
        }
    }

    public void Retirer(int id)
    {
        lock (_verrou) _liste.RemoveAll(d => d.Id == id);
    }

    public IReadOnlyList<DialogueObjet> Actifs()
    {
        lock (_verrou)
        {
            Purger();
            return _liste.ToList();
        }
    }

    private void Purger() => _liste.RemoveAll(d => DateTime.UtcNow - d.Recu > Duree);
}
