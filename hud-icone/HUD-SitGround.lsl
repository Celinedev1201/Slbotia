// HUD SLBot IA — SitGround : le bot s'assoit par terre.
// Reçoit de HUD-menus (llMessageLinked, num 70 ; texte = nom du bot, clé = bot).
// Envoie « !assis » au bot par HUD-envoi (num 10).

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
        if (num != 70) return;
        llMessageLinked(LINK_THIS, 10, "!assis", id);
        llOwnerSay(str + " ← !assis");
    }
}
