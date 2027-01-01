// HUD SLBot IA — envoi des commandes aux bots (un seul rôle : parler au bot)
// Reçoit de HUD-menus (llMessageLinked, num 10) : texte = commande, clé = bot.
// Envoie la commande au bot avec llRegionSayTo, canal 0.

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
        if (num == 10) llRegionSayTo(id, 0, str);
    }
}
