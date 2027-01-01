// HUD SLBot IA : choix du mode (Normal, Family, Intime). Script separe.
// Recoit de HUD-menus (llMessageLinked, num 90) : texte = "mode", cle = bot vise.
// Envoie la commande "!mode ..." a HUD-envoi (num 10), qui la dit au bot en canal 0.
// Intime : le bot refuse si la personne n'est pas le proprietaire.

integer gCanal;
integer gEcoute;
key gBot;

list BOUTONS = ["Normal", "Family", "Intime", "Fermer"];

default
{
    state_entry()
    {
        gCanal = -2000000 - (integer)llFrand(1000000.0);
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
        if (num != 90 || str != "mode" || id == NULL_KEY) return;
        gBot = id;
        if (gEcoute) llListenRemove(gEcoute);
        gEcoute = llListen(gCanal, "", llGetOwner(), "");
        llDialog(llGetOwner(), "Mode du bot : normal, family ou intime (intime reserve a la proprietaire).", BOUTONS, gCanal);
        llSetTimerEvent(60.0);
    }

    listen(integer canal, string nom, key qui, string choix)
    {
        llSetTimerEvent(0.0);
        if (gEcoute) llListenRemove(gEcoute);
        gEcoute = 0;
        if (choix == "Normal") llMessageLinked(LINK_SET, 10, "!mode normal", gBot);
        else if (choix == "Family") llMessageLinked(LINK_SET, 10, "!mode family", gBot);
        else if (choix == "Intime") llMessageLinked(LINK_SET, 10, "!mode intime", gBot);
    }

    timer()
    {
        llSetTimerEvent(0.0);
        if (gEcoute) llListenRemove(gEcoute);
        gEcoute = 0;
    }
}
