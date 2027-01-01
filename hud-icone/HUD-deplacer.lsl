// HUD SLBot IA — Se déplacer : boîte de saisie de l'UUID de l'objet, puis « !aller <uuid> ».
// Reçu : 13 = ouvrir la boîte (texte = nom du bot, clé = bot)   <- HUD-menus
// Envoyé : 10 = commande au bot (texte = commande, clé = bot)    -> HUD-envoi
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
        if (num == 13)
        {
            cibleNom = str;
            cibleKey = id;
            llListenRemove(ecoute);
            ecoute = llListen(canal, "", llGetOwner(), "");
            llTextBox(llGetOwner(), "UUID de l'objet vers lequel aller " + cibleNom + " :", canal);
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
            llMessageLinked(LINK_THIS, 10, "!aller " + uuid, cibleKey);
            llOwnerSay(cibleNom + " ← !aller " + uuid);
        }
        llMessageLinked(LINK_THIS, 50, cibleNom, cibleKey);
    }

    timer()
    {
        llListenRemove(ecoute);
        llSetTimerEvent(0.0);
    }
}
