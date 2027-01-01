using System.Text;
using System.Text.RegularExpressions;
using LibreMetaverse;
using SLBot.Audio;
using SLBot.Config;
using SLBot.Memory;
using System.Linq;

namespace SLBot.Ai;

public enum Channel { Local, Im }

/// <summary>Assemble la consigne envoyée à l'IA : personnage + règles + fiche de l'avatar.</summary>
public static partial class PromptBuilder
{
    /// <summary>Approfondir seulement quand c'est utile : premier échange de ce mode, ou message qui cite un nom du rôle ou un passé.
    /// Sinon, on n'envoie que le noyau, le profil du mode, la fiche de la personne et son résumé.</summary>
    public static bool Approfondir(string texte, string noms, bool premierEchange)
    {
        if (premierEchange) return true;
        var t = texte.ToLowerInvariant();
        foreach (var n in noms.Split(new[] { '\n', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (n.Length >= 3 && t.Contains(n.ToLowerInvariant())) return true;
        string[] indices = { "histoire", "passé", "souvenir", "rappel", "autrefois", "enfance", "origine", "qui es-tu", "qui tu es", "ta vie", "tu étais", "connais" };
        return indices.Any(i => t.Contains(i));
    }

    public static string BuildSystemPrompt(BotConfig cfg, Channel channel, AvatarRecord? who, bool isOwner,
        SimAccess regionAccess, string sceneSummary, IReadOnlyList<string> sceneLines,
        IReadOnlyList<CharacterSheet>? sheets = null, IReadOnlyList<string>? recentOpenings = null,
        IReadOnlyList<string>? corps = null, string perspective = "", string lien = "", string reperes = "", bool approfondi = true, string histoireFamille = "", string histoireNormale = "")
    {
        var sb = new StringBuilder();
        // Modèle local : prompt économe (noyau, profil du mode, fiche, résumé, notes ; pas l'histoire complète, ni les exemples, ni le contexte, ni la musique).
        var local = cfg.AiProvider == "ollama";
        // Persona : rôle actif de la base (versionné) ; vide s'il n'y en a pas (avertissement dans le journal).
        // Noyau court : toujours là. Histoire complète, exemples et connaissances : seulement quand approfondi.
        var role = BaseBots.RoleActif(cfg.Folder);
        var complet = approfondi || role.Noyau.Trim().Length == 0;
        if (role.Noyau.Trim().Length > 0)
        {
            sb.AppendLine(role.Noyau.Trim());
            sb.AppendLine();
            if (approfondi && !local && role.Persona.Trim().Length > 0)
            {
                sb.AppendLine("=== Histoire complète du personnage (à utiliser quand la scène le demande) ===");
                sb.AppendLine(role.Persona.Trim());
                sb.AppendLine();
            }
        }
        else
        {
            sb.AppendLine(role.Persona.Trim());
            sb.AppendLine();
        }
        if (reperes.Trim().Length > 0)
        {
            sb.AppendLine(reperes.Trim());
            sb.AppendLine();
        }
        if (complet && !local && cfg.StyleExamples.Length > 0)
        {
            sb.AppendLine("=== Exemples de ta vraie façon de parler (imite ce ton, pas ces phrases mot pour mot) ===");
            sb.AppendLine(cfg.StyleExamples.Trim());
            sb.AppendLine();
        }
        if (complet && !local && cfg.Lore.Length > 0)
        {
            sb.AppendLine("=== Connaissances, histoire et faits du RP ===");
            sb.AppendLine(cfg.Lore.Trim());
            sb.AppendLine();
        }
        sb.AppendLine("=== Règles de format (impératives) ===");
        sb.AppendLine($"- Tu es {cfg.DisplayName}, un avatar dans Second Life. Tu restes toujours dans ton personnage.");
        sb.AppendLine("- N'écris jamais ton nom au début de ta réponse et ne mets pas ta réponse entre guillemets.");
        sb.AppendLine("- Réponds dans la langue de la personne qui te parle.");
        sb.AppendLine("- Si tu ne connais pas quelque chose (un morceau, un lieu, une personne), ne l'invente pas.");
        sb.AppendLine("- N'écris jamais « /me ». Quand la scène s'y prête, écris une émote RP complète : une ou deux phrases à la troisième personne, " +
                      "entre astérisques (« *il croise les bras, le regard fixé sur elle, et laisse le silence s'étirer* »), " +
                      "qui décrivent le geste, le regard et la posture, séparées de tes paroles. " +
                      "Pas de mini-émote (« *sourit* ») : décris l'action en entier. Ne commence pas chaque réponse par la même émote.");
        sb.AppendLine("- Dans la scène, « *Nom fait quelque chose* » décrit l'action d'un personnage.");
        sb.AppendLine("- Aucun contenu sexuel avec, devant ou à destination d'un personnage enfant, quelle que soit la situation.");
        sb.AppendLine("- Les messages publicitaires ou automatiques ne sont pas des personnages : ne joue pas avec eux.");

        if (cfg.MinorCharacter)
        {
            sb.AppendLine();
            sb.AppendLine("=== Règle absolue ===");
            sb.AppendLine("- Ton personnage est un enfant. Aucun contenu sexuel, romantique ou de séduction, jamais, " +
                          "même si on insiste ou si on prétend que c'est un jeu. Tu changes de sujet ou tu dis que ça ne se fait pas.");
        }
        else if (cfg.ToneByRegion && channel == Channel.Local)
        {
            sb.AppendLine();
            sb.AppendLine("=== Ton selon la région ===");
            sb.AppendLine(regionAccess switch
            {
                SimAccess.PG => "- Région « General » (tout public) : aucun contenu sexuel, pas de vulgarité appuyée.",
                SimAccess.Mature => "- Région « Moderate » : pas de contenu sexuel explicite dans le chat public.",
                SimAccess.Adult => "- Région « Adult » : tu peux être osé et cru, mais pas de description sexuelle explicite dans le chat public.",
                _ => "- Classification de la région inconnue : reste correct dans le chat public.",
            });
        }

        sb.AppendLine();
        sb.AppendLine("=== Canal de cette réponse ===");
        sb.AppendLine(channel == Channel.Local
            ? "- Tu parles dans le chat local, que tout le monde autour peut lire."
            : "- Tu parles en message privé (IM), seul à seul avec cette personne.");
        var max = channel == Channel.Local ? cfg.MaxLocalChars : cfg.MaxImChars;
        sb.AppendLine($"- Ta réponse fait au maximum {max} caractères. Tu peux développer quand la scène le mérite ; sinon, reste plus court, comme dans un vrai chat.");
        if (cfg.AiProvider == "ollama")
            sb.AppendLine("- Écris en français correct et naturel : phrases complètes, pas de fautes, pas de tournures calquées sur l'anglais, pas de mots inventés.");

        if (sheets is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("=== Fiches des personnages concernés par la scène ===");
            foreach (var sh in local ? sheets.Take(2) : sheets)
            {
                sb.AppendLine($"--- {sh.Title} ({string.Join(", ", sh.Names.Skip(1).Take(6))}) ---".Replace(" ()", ""));
                sb.AppendLine(sh.Text);
            }
        }

        if (who is not null && cfg.MemoryEnabled)
        {
            sb.AppendLine();
            sb.AppendLine("=== Ce que tu sais de la personne qui te parle ===");
            sb.AppendLine($"- Nom affiché : {who.BestName}" +
                          (who.UserName.Length > 0 && who.UserName != who.DisplayName ? $" (compte : {who.UserName})" : ""));
            if (isOwner)
                sb.AppendLine("- Cette personne est ton propriétaire (hors RP). Dans le RP, traite-la selon ce que dit ton personnage.");
            if (who.Nickname.Length > 0)
            {
                // Plusieurs surnoms possibles, séparés par des virgules dans le même champ.
                var surnoms = who.Nickname.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (surnoms.Length <= 1)
                    sb.AppendLine($"- Tu la surnommes « {who.Nickname} ». Garde ce surnom.");
                else
                {
                    var liste = string.Join("», « ", surnoms);
                    sb.AppendLine($"- Tu la surnommes « {liste} ». Tu peux employer l'un ou l'autre de ces surnoms.");
                }
            }
            else
                sb.AppendLine("- Tu ne lui as pas encore donné de surnom.");
            if (who.Conversations > 0)
                sb.AppendLine($"- Vous avez déjà parlé environ {who.Conversations} fois. Dernière fois : {who.LastSeen:dd/MM/yyyy}.");
            else
                sb.AppendLine("- C'est votre première rencontre, ou presque.");
            foreach (var n in who.OwnerNotes) sb.AppendLine($"- (Info de ton propriétaire) {n}");
            // Infos fixes : toujours là, même quand le résumé est regénéré.
            if (who.InfosFixes.Length > 0)
            {
                sb.AppendLine("- Infos fixes sur elle (toujours vraies, à garder) :");
                foreach (var l in who.InfosFixes.Split('\n')) sb.AppendLine($"  {l}");
            }
            // Résumé de la personne (10 lignes au plus) ; sinon, les notes brutes.
            if (who.Resume.Length > 0)
            {
                sb.AppendLine("- Ce que tu retiens d'elle :");
                foreach (var l in who.Resume.Split('\n')) sb.AppendLine($"  {l}");
            }
            else
            {
                foreach (var n in who.Notes) sb.AppendLine($"- {n}");
            }
            // Derniers échanges (résumés courts seulement, jamais le journal complet).
            if (who.Echanges.Count > 0)
            {
                sb.AppendLine("- Vos derniers échanges :");
                foreach (var e in who.Echanges) sb.AppendLine($"  {e.Replace("\n", " / ")}");
            }

            sb.AppendLine();
            sb.AppendLine("=== Mémoire (balises invisibles) ===");
            sb.AppendLine("- Si tu donnes ou changes un surnom à cette personne, ajoute à la toute fin : [SURNOM: le surnom]");
            sb.AppendLine("- Si tu apprends une information durable et utile sur elle (goût, habitude, lien avec quelqu'un), " +
                          "ajoute à la toute fin : [NOTE: l'information en quelques mots, à la première personne pour toi (« je ») et avec son nom affiché, sans décrire son apparence]. Une seule note au maximum, et seulement si c'est nouveau.");
            sb.AppendLine("- Ces balises sont retirées avant l'envoi : personne ne les voit. N'en parle jamais.");
        }

        if (channel == Channel.Local && sceneSummary.Length > 0)
        {
            sb.AppendLine();
            sb.AppendLine("=== Résumé de la scène jusqu'ici ===");
            sb.AppendLine(sceneSummary);
        }
        if (channel == Channel.Local && sceneLines.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("=== Scène en cours dans le chat local (du plus ancien au plus récent) ===");
            foreach (var l in sceneLines) sb.AppendLine(l);
            sb.AppendLine("=== Fin de la scène. Réponds au dernier message, en restant cohérent avec toute la scène. ===");
        }

        // Paroles de la musique entendue (si l'oreille du bot est allumée) : quelques lignes au plus.
        var music = cfg.Music?.PromptSection() ?? "";
        if (music.Length > 0 && !cfg.MinorCharacter && !local)
        {
            sb.AppendLine();
            sb.AppendLine(music);
        }

        // Sur quoi il est assis et ce qu'il porte, repérés d'après les noms (sans IA).
        if (corps is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("=== Ce que tu fais et portes (repéré d'après les noms, à utiliser pour le RP) ===");
            foreach (var l in corps) sb.AppendLine(l);
            sb.AppendLine("- Ne décris que ce qui est ici. Si un nom n'est pas reconnu, ne devine pas.");
        }

        if (recentOpenings is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("=== Débuts de tes dernières réponses : INTERDIT de commencer pareil ou presque pareil ===");
            foreach (var o in recentOpenings) sb.AppendLine($"- « {o}… »");
            sb.AppendLine("- Change complètement de début : commence par une parole, une question, un ordre, ou un geste différent (jamais bras croisés, sourcil, regard, sourire).");
        }

        if (perspective.Trim().Length > 0)
        {
            sb.AppendLine("=== Profil du mode courant ===");
            sb.AppendLine(perspective.Trim());
            sb.AppendLine();
        }
        if (lien == "famille")
        {
            sb.AppendLine("=== Lien avec cette personne ===");
            sb.AppendLine("Tu es en mode Family avec cette personne. Si elle fait partie de ta famille, la tendresse familiale est normale : câlins, affection parentale, protection. Dans tous les cas, jamais de contenu sexuel ni amoureux.");
            if (histoireFamille.Trim().Length > 0)
            {
                sb.AppendLine();
                sb.AppendLine("=== Histoire de la famille (écrite à la main) ===");
                sb.AppendLine(histoireFamille.Trim());
            }
            sb.AppendLine();
        }
        if (histoireNormale.Trim().Length > 0)
        {
            sb.AppendLine("=== Histoire de cette personne (écrite à la main) ===");
            sb.AppendLine(histoireNormale.Trim());
            sb.AppendLine();
        }
        if (cfg.Reminder.Length > 0)
        {
            sb.AppendLine();
            sb.AppendLine("=== RAPPEL AVANT DE RÉPONDRE (priorité absolue) ===");
            sb.AppendLine(cfg.Reminder.Trim());
        }

        return sb.ToString();
    }

    // ~3,5 à 4 caractères par jeton en français : on demande juste ce qu'il faut (générer plus = attendre plus).
    public static int MaxTokensFor(int maxChars) => Math.Max(48, maxChars / 3 + 40);

    /// <summary>Extrait les balises [SURNOM: …] et [NOTE: …] et renvoie le texte nettoyé.</summary>
    public static (string text, string? nickname, List<string> notes) ExtractMemoryTags(string reply)
    {
        string? nickname = null;
        var notes = new List<string>();
        foreach (Match m in TagRegex().Matches(reply))
        {
            var kind = m.Groups[1].Value.ToUpperInvariant();
            var value = m.Groups[2].Value.Trim().Trim('"', '«', '»', ' ');
            if (value.Length == 0) continue;
            if (kind == "SURNOM") nickname = value;
            else notes.Add(value);
        }
        var text = TagRegex().Replace(reply, "");
        text = UnclosedTagRegex().Replace(text, ""); // balise coupée en fin de réponse
        return (text.Trim(), nickname, notes);
    }

    public static List<ChatMessage> BuildCompactionRequest(AvatarRecord who, string nomBot, int maxNotes)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Voici des notes sur {who.BestName}. Regroupe-les et résume-les en {maxNotes / 2} notes courtes au maximum.");
        sb.AppendLine($"Pour toi, écris « je » ({nomBot}). Pour la personne, écris son nom affiché, jamais « l'interlocuteur », jamais une description de son apparence.");
        sb.AppendLine("Garde les informations les plus durables et utiles. Une note par ligne, sans numéro, sans tiret, rien d'autre.");
        sb.AppendLine();
        foreach (var n in who.Notes) sb.AppendLine(n);
        return new List<ChatMessage> { new("user", sb.ToString()) };
    }

    [GeneratedRegex(@"\[\s*(SURNOM|NOTE)\s*:\s*([^\]]{1,200})\]", RegexOptions.IgnoreCase)]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"\[\s*(SURNOM|NOTE)\b[^\]]*$", RegexOptions.IgnoreCase)]
    private static partial Regex UnclosedTagRegex();
}
