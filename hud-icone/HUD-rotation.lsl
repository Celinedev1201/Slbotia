// HUD SLBot IA — sous-menu Rotation : tourner le bot d'un quart de tour à gauche ou à droite, à l'arrêt (commande « !tourne »).
// Ouvert par HUD-menus (link_message 47, texte = nom du bot, clé = bot). Retour : 50.
// Envoyé : 10 = commande au bot (« !tourne gauche » ou « !tourne droite ») -> HUD-envoi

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

afficherRotation()
{
    ouvrir("Rotation de " + cibleNom + " :\nGauche ou Droite : un quart de tour sur place",
        ["Gauche", "Droite", "Retour"]);
}

envoyerRotation(string cote)
{
    llMessageLinked(LINK_THIS, 10, "!tourne " + cote, cibleKey);
    llOwnerSay(cibleNom + " ← !tourne " + cote);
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
        if (num == 47)
        {
            cibleNom = str;
            cibleKey = id;
            afficherRotation();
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
        if (msg == "Gauche") envoyerRotation("gauche");
        else if (msg == "Droite") envoyerRotation("droite");
        afficherRotation();
    }

    timer()
    {
        llListenRemove(ecoute);
        llSetTimerEvent(0.0);
    }
}
