// HUD SLBot IA — statut des bots (demande et réponse)
// Reçoit de HUD-menus (llMessageLinked, num 11, clé = bot) : demande le statut à ce bot.
// La réponse arrive sur un canal privé, filtrée sur le bot ; seules les lignes « [statut] » sont affichées.

integer canalStatut;
integer ecouteStatut;

default
{
    state_entry()
    {
        canalStatut = -1 - (integer)llFrand(1000000000.0);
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
        if (num != 11) return;
        llListenRemove(ecouteStatut);
        ecouteStatut = llListen(canalStatut, "", id, "");
        llRegionSayTo(id, 0, "!statut @" + (string)canalStatut);
        llSetTimerEvent(60.0);
    }

    listen(integer ch, string name, key k, string msg)
    {
        if (llSubStringIndex(msg, "[statut]") == 0) llOwnerSay(msg);
    }

    timer()
    {
        llListenRemove(ecouteStatut);
        llSetTimerEvent(0.0);
    }
}
