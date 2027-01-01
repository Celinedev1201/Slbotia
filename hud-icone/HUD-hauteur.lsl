// HUD SLBot IA — sous-menu Hauteur : +0,1 / -0,1 m par clic, Reset à 0 (commande « !hover »).
// Ouvert par HUD-menus (link_message 46, texte = nom du bot, clé = bot). Retour : 50.
// Envoyé : 10 = commande au bot (« !hover +0.1 », « !hover -0.1 » ou « !hover 0 ») -> HUD-envoi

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

afficherHauteur()
{
    ouvrir("Hauteur de " + cibleNom + " :\n+0,1 / -0,1 : un pas de 0,1 m à chaque clic\nReset : remet à 0",
        ["+0,1", "-0,1", "Reset", "Retour"]);
}

envoyerHover(string valeur)
{
    llMessageLinked(LINK_THIS, 10, "!hover " + valeur, cibleKey);
    llOwnerSay(cibleNom + " ← !hover " + valeur);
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
        if (num == 46)
        {
            cibleNom = str;
            cibleKey = id;
            afficherHauteur();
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
        if (msg == "+0,1") envoyerHover("+0.1");
        else if (msg == "-0,1") envoyerHover("-0.1");
        else if (msg == "Reset") envoyerHover("0");
        afficherHauteur();
    }

    timer()
    {
        llListenRemove(ecoute);
        llSetTimerEvent(0.0);
    }
}
