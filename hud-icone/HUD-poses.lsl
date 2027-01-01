// HUD SLBot IA — sous-menu Poses objet.
// Deux sources :
//  1) Objet avec menu de dialogue (AVsitter) : le bot relaie son menu sur canalRelais
//     (« [dialogue] id|objet|texte|bouton1|bouton2... »). Un clic envoie « !dialogue <id> <numéro> ».
//  2) Sinon : les noms des animations de l'objet, reçus du bot sur canalPoses (« [poses]|Nom|... »).
//     Un clic envoie « !poseobjet <numéro> ».
// Ouvert par HUD-menus (link 42, texte = nom du bot, clé = bot). Assis (link 44) : charge sans menu.
// Retour : link 50.

integer canal;
integer ecoute;
integer canalPoses;
integer ecoutePoses;
integer canalRelais;
integer ecouteRelais;
list poseBoutons;        // noms des animations (coupés), dans l'ordre du bot : bouton k = pose k
list dialoguesBoutons;   // boutons du menu de l'objet (dernier menu relayé par le bot)
integer dialogueId;      // numéro du menu de l'objet, pour « !dialogue <id> <numéro> »
integer modeDialogue;    // TRUE : on affiche le menu de l'objet ; FALSE : la liste des noms
string cibleNom;
key cibleKey;
integer ouvert;
integer enAttente;       // TRUE juste après « S'asseoir » : on attend que le bot soit assis

string coupe(string s)
{
    s = llStringTrim(s, STRING_TRIM);
    if (llStringLength(s) > 20) s = llGetSubString(s, 0, 19);
    if (s == "") s = "?";
    return s;
}

ouvrir(string texte, list boutons)
{
    llListenRemove(ecoute);
    ecoute = llListen(canal, "", llGetOwner(), "");
    llDialog(llGetOwner(), texte, boutons, canal);
    llSetTimerEvent(60.0);
}

// Demande au bot les noms de ses animations ; réponse sur canalPoses.
demander()
{
    llListenRemove(ecoutePoses);
    ecoutePoses = llListen(canalPoses, "", cibleKey, "");
    llMessageLinked(LINK_THIS, 10, "!poseobjet @" + (string)canalPoses, cibleKey);
}

// Active le relais des menus de l'objet vers canalRelais ; le bot l'envoie à chaque nouveau menu.
activerRelais()
{
    llListenRemove(ecouteRelais);
    ecouteRelais = llListen(canalRelais, "", cibleKey, "");
    llMessageLinked(LINK_THIS, 10, "!dialogue @" + (string)canalRelais, cibleKey);
}

montrer()
{
    ouvert = TRUE;
    list b = [];
    integer i;
    integer nd = llGetListLength(dialoguesBoutons);
    if (modeDialogue && nd > 0)
    {
        for (i = 0; i < nd && i < 8; ++i) b += [coupe(llList2String(dialoguesBoutons, i))];
        b += ["Liste", "Stop anim", "Retour"];
        ouvrir("Menu de l'objet pour " + cibleNom + " :", b);
        return;
    }
    b = ["Liste"];
    integer n = llGetListLength(poseBoutons);
    for (i = 0; i < n && i < 8; ++i) b += [llList2String(poseBoutons, i)];
    if (nd > 0) b += ["Menu objet"];
    b += ["Stop anim", "Retour"];
    if (n == 0) ouvrir("Poses de l'objet assis (Liste pour les charger)", b);
    else ouvrir("Poses de l'objet assis", b);
}

default
{
    state_entry()
    {
        canal = -1 - (integer)llFrand(1000000000.0);
        canalPoses = -1 - (integer)llFrand(1000000000.0);
        canalRelais = -1 - (integer)llFrand(1000000000.0);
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
        if (num == 44)
        {
            // Assis sur un objet : charger les noms et écouter le menu de l'objet, sans ouvrir le menu.
            cibleNom = str;
            cibleKey = id;
            poseBoutons = [];
            enAttente = TRUE;
            activerRelais();
            llSetTimerEvent(3.0);
        }
        else if (num == 42)
        {
            cibleNom = str;
            cibleKey = id;
            poseBoutons = [];
            demander();
            activerRelais();
            montrer();
        }
    }

    listen(integer ch, string name, key who, string msg)
    {
        if (ch == canalRelais)
        {
            // Menu de l'objet relayé par le bot : « [dialogue] id|objet|texte|bouton1|bouton2... »
            list m = llParseString2List(msg, ["|"], []);
            string tete = llList2String(m, 0);
            if (llGetSubString(tete, 0, 9) != "[dialogue]") return;
            dialogueId = (integer)llGetSubString(tete, 11, -1);
            dialoguesBoutons = llList2List(m, 3, -1);
            modeDialogue = TRUE;
            if (ouvert) montrer();
            return;
        }

        if (ch == canalPoses)
        {
            // Réponse du bot : « [poses]|Nom1|Nom2... » (8 au maximum)
            llListenRemove(ecoutePoses);
            list m = llParseString2List(msg, ["|"], []);
            if (llList2String(m, 0) != "[poses]") return;
            poseBoutons = [];
            integer p;
            integer np = llGetListLength(m);
            for (p = 1; p < np && p <= 8; ++p) poseBoutons += [coupe(llList2String(m, p))];
            if (ouvert) montrer();
            return;
        }

        llSetTimerEvent(60.0);
        if (msg == "Retour")
        {
            ouvert = FALSE;
            llListenRemove(ecoute);
            llSetTimerEvent(0.0);
            llMessageLinked(LINK_THIS, 50, cibleNom, cibleKey);
            return;
        }
        if (msg == "Liste") { modeDialogue = FALSE; poseBoutons = []; demander(); montrer(); return; }
        if (msg == "Stop anim") { llMessageLinked(LINK_THIS, 10, "!poseobjet stop", cibleKey); montrer(); return; }

        if (modeDialogue && llGetListLength(dialoguesBoutons) > 0)
        {
            // Clic sur un bouton du menu de l'objet
            integer d;
            integer nd = llGetListLength(dialoguesBoutons);
            for (d = 0; d < nd && d < 8; ++d)
                if (coupe(llList2String(dialoguesBoutons, d)) == msg)
                {
                    llMessageLinked(LINK_THIS, 10, "!dialogue " + (string)dialogueId + " " + (string)(d + 1), cibleKey);
                    dialoguesBoutons = [];
                    montrer();
                    return;
                }
            montrer();
            return;
        }

        if (msg == "Menu objet") { modeDialogue = TRUE; montrer(); return; }

        integer k = llListFindList(poseBoutons, [msg]);
        if (k >= 0) llMessageLinked(LINK_THIS, 10, "!poseobjet " + (string)(k + 1), cibleKey);
        montrer();
    }

    timer()
    {
        if (enAttente)
        {
            enAttente = FALSE;
            demander();
            llSetTimerEvent(60.0);
            return;
        }
        ouvert = FALSE;
        llListenRemove(ecoute);
        llListenRemove(ecoutePoses);
        llSetTimerEvent(0.0);
    }
}
