using SLBot.Ai;
using SLBot.Util;

namespace SLBot.Conversation;

/// <summary>
/// Mémoire de la scène de roleplay en cours dans le chat local :
/// les dernières lignes de tout le monde (bot compris), dans l'ordre,
/// plus un résumé de ce qui s'est passé avant, tenu à jour par l'IA.
/// Après un long silence, une nouvelle scène commence.
/// </summary>
public sealed class SceneMemory
{
    private readonly int _maxLines;
    private readonly int _maxLineChars;
    private readonly bool _summarize;
    private readonly TimeSpan _newSceneAfter;
    private readonly LinkedList<string> _lines = new();
    private readonly LinkedList<string> _speakers = new();
    private readonly object _sync = new();
    private string _summary = "";
    private DateTime _lastLine = DateTime.MinValue;
    private int _summarizing;
    private readonly List<string> _toSummarize = new();

    public SceneMemory(int maxLines, int maxLineChars, bool summarize, int newSceneAfterMinutes)
    {
        _maxLines = Math.Max(4, maxLines);
        _maxLineChars = Math.Max(100, maxLineChars);
        _summarize = summarize;
        _newSceneAfter = TimeSpan.FromMinutes(Math.Max(1, newSceneAfterMinutes));
    }

    /// <summary>Restaure une scène sauvegardée dans la base (sans relancer de résumé).</summary>
    public void Charger(string summary, IEnumerable<string> lignes)
    {
        lock (_sync)
        {
            _summary = summary;
            foreach (var l in lignes) _lines.AddLast(l);
            while (_lines.Count > _maxLines) _lines.RemoveFirst();
        }
    }

    /// <summary>Ajoute une ligne. Les émotes « /me sourit » deviennent « *Nom sourit* ».</summary>
    public void Add(string from, string text, AiClient? ai, CancellationToken ct)
    {
        var startSummary = false;
        lock (_sync)
        {
            if (_lastLine != DateTime.MinValue && DateTime.UtcNow - _lastLine > _newSceneAfter)
            {
                _lines.Clear();
                _speakers.Clear();
                _summary = "";
                Log.Info("Nouvelle scène (long silence) : la mémoire de scène repart de zéro.");
            }
            _lastLine = DateTime.UtcNow;

            _lines.AddLast(FormatLine(from, text, _maxLineChars));
            _speakers.AddLast(from);

            if (_lines.Count > _maxLines)
            {
                // On retire le tiers le plus ancien ; s'il est activé, le résumé le garde en mémoire.
                var removeCount = Math.Max(1, _maxLines / 3);
                var removed = new List<string>();
                for (var i = 0; i < removeCount && _lines.Count > 0; i++)
                {
                    removed.Add(_lines.First!.Value);
                    _lines.RemoveFirst();
                    if (_speakers.Count > 0) _speakers.RemoveFirst();
                }
                if (_summarize && ai is not null)
                {
                    _toSummarize.AddRange(removed);
                    startSummary = true;
                }
            }
        }

        if (startSummary && Interlocked.CompareExchange(ref _summarizing, 1, 0) == 0)
            _ = Task.Run(() => SummarizeLoopAsync(ai!, ct));
    }

    public (string summary, List<string> lines) Snapshot()
    {
        lock (_sync)
        {
            if (_lastLine != DateTime.MinValue && DateTime.UtcNow - _lastLine > _newSceneAfter)
                return ("", new List<string>());
            return (_summary, _lines.ToList());
        }
    }

    /// <summary>Noms des personnages qui ont parlé récemment dans la scène.</summary>
    public List<string> RecentSpeakers()
    {
        lock (_sync)
        {
            if (_lastLine != DateTime.MinValue && DateTime.UtcNow - _lastLine > _newSceneAfter) return new();
            return _speakers.Distinct().ToList();
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _lines.Clear();
            _speakers.Clear();
            _summary = "";
            _toSummarize.Clear();
        }
    }

    public static string FormatLine(string from, string text, int maxChars)
    {
        var t = TextTools.CollapseSpaces(text);
        if (t.StartsWith("/me ", StringComparison.OrdinalIgnoreCase) || t.StartsWith("/me'", StringComparison.OrdinalIgnoreCase))
        {
            var action = TextTools.Shorten(t[3..].Trim(), maxChars);
            return action.StartsWith('\'') ? $"*{from}{action}*" : $"*{from} {action}*";
        }
        return $"{from} : {TextTools.Shorten(t, maxChars)}";
    }

    private async Task SummarizeLoopAsync(AiClient ai, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                string previousSummary;
                List<string> removed;
                lock (_sync)
                {
                    if (_toSummarize.Count == 0) return;
                    removed = new List<string>(_toSummarize);
                    _toSummarize.Clear();
                    previousSummary = _summary;
                }
                await SummarizeOnceAsync(ai, previousSummary, removed, ct);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _summarizing, 0);
        }
    }

    private async Task SummarizeOnceAsync(AiClient ai, string previousSummary, List<string> removed, CancellationToken ct)
    {
        try
        {
            var prompt =
                "Tu tiens le résumé d'une scène de roleplay dans Second Life.\n" +
                (previousSummary.Length > 0 ? $"Résumé actuel :\n{previousSummary}\n\n" : "") +
                "Nouveaux passages à intégrer :\n" + string.Join("\n", removed) + "\n\n" +
                "Écris le nouveau résumé complet, en français, en 1200 caractères au maximum : " +
                "qui est présent, ce qui s'est passé, les relations et les détails importants à retenir pour la suite. " +
                "Seulement le résumé, rien d'autre.";
            var summary = await ai.CompleteAsync(new List<ChatMessage> { new("user", prompt) }, 500, ct);
            summary = TextTools.Shorten(summary, 1500);
            if (summary.Length > 0)
                lock (_sync) _summary = summary;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"Résumé de scène impossible : {ex.Message}");
        }
    }
}
