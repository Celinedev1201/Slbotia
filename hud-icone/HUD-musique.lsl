// HUD SLBot IA — sous-menu Musique (commandes !musique du bot).
// Ouvert par HUD-menus (link_message 40, texte = nom du bot, clé = bot). Retour : 50.

integer canal;
integer ecoute;
string cibleNom;
key cibleKey;

ouvrir(string texte, list boutons)
{
    llListenRemove(ecoute);
    ecoute = llListen(canal, "", llGetOwner(), "");
    llDialog(llGetOwner(), texte, boutons, canal);
    llSetTimerEvent(60.0);
}

afficherMusique()
{
    ouvrir("Musique de " + cibleNom + " :\nFlux : musique de la parcelle\nCâble : son de Firestorm via VB-CABLE\nSortie : sortie son Windows\nÉteindre : arrêter l'oreille",
        ["Flux", "Câble", "Sortie", "Éteindre", "État", "Retour"]);
}

default
{
    state_entry()
    {
        canal = -1 - (integer)llFrand(1000000000.0);
    }

    changed(integer c)
    {
        if (c & (CHANGED_INVENTORY | CHANGED_OWNER)) llResetScript();
    }

    attach(key id)
    {
        if (id != NULL_KEY) llResetScript();
    }

    link_message(integer sender, integer num, string str, key id)
    {
        if (num == 40)
        {
            cibleNom = str;
            cibleKey = id;
            afficherMusique();
        }
    }

    listen(integer ch, string name, key who, string msg)
    {
        llSetTimerEvent(60.0);
        if (msg == "Retour")
        {
            llListenRemove(ecoute);
            llSetTimerEvent(0.0);
            llMessageLinked(LINK_THIS, 50, cibleNom, cibleKey);
            return;
        }
        if (msg == "Flux") llMessageLinked(LINK_THIS, 10, "!musique flux", cibleKey);
        else if (msg == "Câble") llMessageLinked(LINK_THIS, 10, "!musique cable", cibleKey);
        else if (msg == "Sortie") llMessageLinked(LINK_THIS, 10, "!musique sortie", cibleKey);
        else if (msg == "Éteindre") llMessageLinked(LINK_THIS, 10, "!musique off", cibleKey);
        else if (msg == "État") llMessageLinked(LINK_THIS, 10, "!musique", cibleKey);
        afficherMusique();
    }

    timer()
    {
        llListenRemove(ecoute);
        llSetTimerEvent(0.0);
    }
}
