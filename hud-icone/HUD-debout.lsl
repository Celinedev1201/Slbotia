// HUD SLBot IA — Debout : le bot se lève.
// Reçoit de HUD-menus (llMessageLinked, num 71 ; texte = nom du bot, clé = bot).
// Envoie « !debout » au bot par HUD-envoi (num 10).

default
{
    state_entry()
    {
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
        if (num != 71) return;
        llMessageLinked(LINK_THIS, 10, "!debout", id);
        llOwnerSay(str + " ← !debout");
    }
}
