// HUD SLBot IA — découverte des bots connectés
// Chaque bot connecté annonce « annonce|Nom|uuid|proprietaire » sur le canal -7431, à la connexion puis toutes les 30 s.
// Ce script garde les bots vus depuis moins de 90 s et les envoie à HUD-menus :
//   21 = vider la liste, puis 20 = "bot|nom|uuid" pour chaque bot présent.
// Une annonce n'est retenue que si son émetteur est bien l'avatar nommé dans l'annonce,
// et que son propriétaire est le porteur du HUD (llGetOwner). Pas de mot secret.

integer CANAL_ANNONCE = -7431;   // même canal que CanalAnnonce dans le bot (SlSession.cs)
integer DUREE = 90;              // secondes sans annonce avant de retirer un bot
integer MAX_BOTS = 10;           // limite des boutons d'un menu

list noms;    // noms affichés
list cles;    // UUID des bots, en texte
list vus;     // heure (unix) de la dernière annonce

envoyerListe()
{
    llMessageLinked(LINK_THIS, 21, "", NULL_KEY);
    integer i;
    integer n = llGetListLength(noms);
    for (i = 0; i < n; ++i)
        llMessageLinked(LINK_THIS, 20, "bot|" + llList2String(noms, i) + "|" + llList2String(cles, i), NULL_KEY);
}

// Retire les bots muets depuis plus de DUREE secondes. Renvoie TRUE si la liste a changé.
integer purger()
{
    integer modif = FALSE;
    integer t = llGetUnixTime();
    integer i;
    for (i = llGetListLength(vus) - 1; i >= 0; --i)
    {
        if (t - llList2Integer(vus, i) > DUREE)
        {
            noms = llDeleteSubList(noms, i, i);
            cles = llDeleteSubList(cles, i, i);
            vus = llDeleteSubList(vus, i, i);
            modif = TRUE;
        }
    }
    return modif;
}

default
{
    state_entry()
    {
        noms = []; cles = []; vus = [];
        llListen(CANAL_ANNONCE, "", NULL_KEY, "");
        llSetTimerEvent(30.0);
        envoyerListe();
    }

    changed(integer c)
    {
        if (c & (CHANGED_INVENTORY | CHANGED_OWNER)) llResetScript();
    }

    attach(key id)
    {
        if (id != NULL_KEY) llResetScript();
    }

    listen(integer ch, string nomEmetteur, key emetteur, string msg)
    {
        if (llSubStringIndex(msg, "annonce|") != 0) return;
        list morceaux = llParseStringKeepNulls(msg, ["|"], []);
        if (llGetListLength(morceaux) < 4) return;
        string nom = llList2String(morceaux, 1);
        key cle = (key)llList2String(morceaux, 2);
        key proprio = (key)llList2String(morceaux, 3);
        if (cle == NULL_KEY || cle != emetteur) return;
        // Seuls les bots dont tu es propriétaire
        if (proprio != llGetOwner()) return;

        integer modif = FALSE;
        integer i = llListFindList(cles, [(string)cle]);
        if (i < 0)
        {
            if (llGetListLength(cles) >= MAX_BOTS) return;
            noms += [nom];
            cles += [(string)cle];
            vus += [llGetUnixTime()];
            modif = TRUE;
        }
        else
        {
            if (llList2String(noms, i) != nom)
            {
                noms = llListReplaceList(noms, [nom], i, i);
                modif = TRUE;
            }
            vus = llListReplaceList(vus, [llGetUnixTime()], i, i);
        }
        if (purger()) modif = TRUE;
        if (modif) envoyerListe();
    }

    timer()
    {
        if (purger()) envoyerListe();
    }
}
