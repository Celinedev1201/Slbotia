// HUD SLBot IA — sous-menu AO : On (attache l'objet AO), Off (détache l'objet AO), Retour.
// Ouvert par HUD-menus (link_message 45, texte = nom du bot, clé = bot). Retour : 50.
// On et Off envoient « !hud attache » et « !hud detache » au bot (même action que la page de connexion).

integer canal;          // boîte de choix (dialogue)
integer ecoute;
string cibleNom;
key cibleKey;
integer ouvert;         // TRUE quand le menu AO est affiché

ouvrir(string texte, list boutons)
{
    llListenRemove(ecoute);
    ecoute = llListen(canal, "", llGetOwner(), "");
    llDialog(llGetOwner(), texte, boutons, canal);
    llSetTimerEvent(60.0);
}

montrer()
{
    ouvert = TRUE;
    ouvrir("AO de " + cibleNom + " : On attache l'objet AO, Off le détache.", ["On", "Off", "Retour"]);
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
        if (num == 45)
        {
            cibleNom = str;
            cibleKey = id;
            montrer();
        }
    }

    listen(integer ch, string name, key who, string msg)
    {
        llSetTimerEvent(60.0);
        if (msg == "Retour")
        {
            ouvert = FALSE;
            llListenRemove(ecoute);
            llSetTimerEvent(0.0);
            llMessageLinked(LINK_THIS, 50, cibleNom, cibleKey);
            return;
        }
        if (msg == "On") { llMessageLinked(LINK_THIS, 10, "!hud attache", cibleKey); montrer(); return; }
        if (msg == "Off") { llMessageLinked(LINK_THIS, 10, "!hud detache", cibleKey); montrer(); return; }
        montrer();
    }

    timer()
    {
        ouvert = FALSE;
        llListenRemove(ecoute);
        llSetTimerEvent(0.0);
    }
}
