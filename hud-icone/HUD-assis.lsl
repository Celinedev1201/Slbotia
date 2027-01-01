// HUD SLBot IA — S'asseoir : boîte de saisie de l'UUID de l'objet, puis « !assis <uuid> ».
// Reçu : 12 = ouvrir la boîte (texte = nom du bot, clé = bot)   <- HUD-menus
// Envoyé : 10 = commande au bot (texte = commande, clé = bot)    -> HUD-envoi
//          44 = charger les noms de poses de l'objet (clé = bot) -> HUD-poses
//          50 = retour au menu principal (texte = nom, clé = bot) -> HUD-menus

integer canal;
integer ecoute;
string cibleNom;
key cibleKey;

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
        if (num == 12)
        {
            cibleNom = str;
            cibleKey = id;
            llListenRemove(ecoute);
            ecoute = llListen(canal, "", llGetOwner(), "");
            llTextBox(llGetOwner(), "UUID de l'objet où asseoir " + cibleNom + " :", canal);
            llSetTimerEvent(60.0);
        }
    }

    listen(integer ch, string name, key who, string msg)
    {
        llListenRemove(ecoute);
        llSetTimerEvent(0.0);
        string uuid = llStringTrim(msg, STRING_TRIM);
        if (uuid == "")
        {
            llOwnerSay("UUID vide : rien envoyé.");
        }
        else
        {
            llMessageLinked(LINK_THIS, 10, "!assis " + uuid, cibleKey);
            llOwnerSay(cibleNom + " ← !assis " + uuid);
            llMessageLinked(LINK_THIS, 44, cibleNom, cibleKey);
        }
        llMessageLinked(LINK_THIS, 50, cibleNom, cibleKey);
    }

    timer()
    {
        llListenRemove(ecoute);
        llSetTimerEvent(0.0);
    }
}
