using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SLBot.Config;
using SLBot.Util;

namespace SLBot.Ai;

public sealed record ChatMessage(string Role, string Content);

public enum AiFailure { Unreachable, Timeout, ModelMissing, BadResponse }

public sealed class AiException(AiFailure kind, string message) : Exception(message)
{
    public AiFailure Kind { get; } = kind;
}

/// <summary>
/// Appelle l'IA locale. Deux formats :
///  - "ollama" : API native d'Ollama (POST /api/chat, stream=false)
///  - "openai" : n'importe quel serveur compatible OpenAI (LM Studio, llama.cpp, fournisseur en ligne)
/// </summary>
public sealed partial class AiClient : IDisposable
{
    private readonly BotConfig _cfg;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private volatile bool _retired; // vrai quand ce client a été remplacé (config IA rechargée à chaud)

    public AiClient(BotConfig cfg)
    {
        _cfg = cfg;
        _http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan }; // délai géré par requête

        if (cfg.AiProvider == "openai" && cfg.AiApiKeyEnvVar.Length > 0)
        {
            // Variable d'environnement d'abord, sinon la clé saisie sur la page (bots/bots.toml).
            var key = Environment.GetEnvironmentVariable(cfg.AiApiKeyEnvVar);
            if (string.IsNullOrEmpty(key))
                key = BotConfig.LireCleLocale(cfg.Folder, cfg.AiApiKeyEnvVar);
            if (string.IsNullOrEmpty(key))
                Log.Warn($"Aucune clé pour {cfg.AiApiKeyEnvVar} (ni variable d'environnement, ni bots/bots.toml) : appel sans clé d'API.");
            else
            {
                Log.AddSecret(key);
                _http.DefaultRequestHeaders.Authorization = new("Bearer", key);
            }
        }
    }

    /// <summary>Vérifie au démarrage que l'IA répond et que le modèle existe.</summary>
    public async Task<bool> CheckAsync(CancellationToken ct)
    {
        try
        {
            var reply = await CompleteAsync(
                new List<ChatMessage> { new("user", "Réponds juste : ok") }, maxTokens: 5, ct);
            Log.Info($"IA prête ({_cfg.AiProvider}, modèle {_cfg.AiModel}).");
            return true;
        }
        catch (AiException ex)
        {
            Log.Warn($"IA pas prête au démarrage : {ex.Message}");
            return false;
        }
    }

    /// <summary>Ollama : retire le modèle de la carte graphique (keep_alive 0). Sans effet pour une IA en ligne.</summary>
    public async Task UnloadAsync(CancellationToken ct)
    {
        if (_cfg.AiProvider != "ollama" || _retired) return;
        try
        {
            using var resp = await _http.PostAsJsonAsync($"{_cfg.AiBaseUrl}/api/generate",
                new Dictionary<string, object> { ["model"] = _cfg.AiModel, ["keep_alive"] = 0 }, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ObjectDisposedException)
        {
            Log.Warn($"Impossible de décharger {_cfg.AiModel} : {ex.Message}");
        }
    }

    public async Task<string> CompleteAsync(List<ChatMessage> messages, int maxTokens, CancellationToken ct, string contexte = "")
    {
        // Une seule requête à la fois par bot : évite d'empiler les demandes sur la carte graphique.
        await _oneAtATime.WaitAsync(ct);
        SLBot.Util.Log.Info($"IA utilisée : {_cfg.AiProvider} / {_cfg.AiModel}");
        try
        {
            if (_retired)
                throw new AiException(AiFailure.Unreachable, "la configuration IA vient de changer, redemande ta phrase");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(_cfg.AiTimeoutSeconds));
            try
            {
                var raw = _cfg.AiProvider == "ollama"
                    ? await CallOllamaAsync(messages, maxTokens, timeout.Token, contexte)
                    : await CallOpenAiAsync(messages, maxTokens, timeout.Token);
                return StripThinking(raw).Trim();
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new AiException(AiFailure.Timeout,
                    $"l'IA n'a pas répondu en {_cfg.AiTimeoutSeconds} s (modèle trop lourd pour la carte graphique ?)");
            }
            catch (HttpRequestException ex) when (ex.StatusCode is null)
            {
                throw new AiException(AiFailure.Unreachable,
                    $"impossible de joindre l'IA à {_cfg.AiBaseUrl}. Ollama est-il lancé ? ({ex.Message})");
            }
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    private async Task<string> CallOllamaAsync(List<ChatMessage> messages, int maxTokens, CancellationToken ct, string contexte = "")
    {
        var body = new JsonObject
        {
            ["model"] = _cfg.AiModel,
            ["stream"] = false,
            ["keep_alive"] = $"{_cfg.AiKeepAliveMinutes}m",
            ["messages"] = new JsonArray(messages.Select(m =>
                (JsonNode)new JsonObject { ["role"] = m.Role, ["content"] = m.Content }).ToArray()),
            ["options"] = new JsonObject
            {
                ["temperature"] = 0.75,
                ["top_p"] = 0.9,
                ["num_predict"] = Math.Min(maxTokens, 320), // réponses de longueur moyenne
                ["num_ctx"] = Math.Min(_cfg.AiContextTokens, 8192), // au-delà, le modèle local lague
                ["repeat_penalty"] = 1.08,
            },
        };
        body["think"] = false; // réflexion toujours coupée pour le modèle local (sinon réponses vides)

        using var resp = await _http.PostAsJsonAsync($"{_cfg.AiBaseUrl}/api/chat", body, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);

        if (resp.StatusCode == HttpStatusCode.NotFound)
            throw new AiException(AiFailure.ModelMissing,
                $"modèle « {_cfg.AiModel} » introuvable. Télécharge-le avec : ollama pull {_cfg.AiModel}");
        if (!resp.IsSuccessStatusCode)
            throw new AiException(AiFailure.BadResponse, $"Ollama a répondu {(int)resp.StatusCode} : {Shorten(text)}");

        try
        {
            var json = JsonNode.Parse(text);
            var content = json?["message"]?["content"]?.GetValue<string>() ?? "";
            var pTok = json?["prompt_eval_count"]?.GetValue<long>() ?? 0;
            var gTok = json?["eval_count"]?.GetValue<long>() ?? 0;
            var gNs = json?["eval_duration"]?.GetValue<long>() ?? 0;
            var totalNs = json?["total_duration"]?.GetValue<long>() ?? 0;
            if (gNs > 0)
                Log.Info($"IA locale ({_cfg.AiModel}{(contexte.Length > 0 ? ", " + contexte : "")}) : {pTok} jetons envoyés, {gTok} générés, {totalNs / 1e9:0.0} s, {gTok / (gNs / 1e9):0.0} jetons/s.");
            if (content.Trim().Length == 0)
            {
                // Diagnostic : une réponse vide vient souvent d'une réflexion qui prend toute la place (limite de jetons) ou d'un arrêt immédiat.
                var reflexion = json?["message"]?["thinking"]?.GetValue<string>() ?? "";
                var raison = json?["done_reason"]?.GetValue<string>() ?? "inconnue";
                var jetons = json?["eval_count"]?.ToString() ?? "inconnu";
                Log.Warn($"Ollama a renvoyé une réponse vide (raison : {raison}, jetons générés : {jetons}, " +
                         $"réflexion : {reflexion.Length} car., limite demandée : {maxTokens} jetons, réflexion désactivée : {_cfg.AiDisableThinking}).");
            }
            return content;
        }
        catch (JsonException)
        {
            throw new AiException(AiFailure.BadResponse, $"réponse d'Ollama illisible : {Shorten(text)}");
        }
    }

    private async Task<string> CallOpenAiAsync(List<ChatMessage> messages, int maxTokens, CancellationToken ct)
    {
        // « …/v1 » (Mistral, LM Studio) ou « …/openai » (Gemini) : il ne manque que /chat/completions.
        var url = _cfg.AiBaseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ||
                  _cfg.AiBaseUrl.EndsWith("/openai", StringComparison.OrdinalIgnoreCase)
            ? $"{_cfg.AiBaseUrl}/chat/completions"
            : $"{_cfg.AiBaseUrl}/v1/chat/completions";
        var gemini = _cfg.AiBaseUrl.Contains("googleapis.com", StringComparison.OrdinalIgnoreCase);

        var body = new JsonObject
        {
            ["model"] = _cfg.AiModel,
            ["stream"] = false,
            ["temperature"] = _cfg.AiTemperature,
            ["messages"] = new JsonArray(messages.Select(m =>
                (JsonNode)new JsonObject { ["role"] = m.Role, ["content"] = m.Content }).ToArray()),
        };
        if (gemini)
        {
            // Gemini réfléchit toujours et compte cette réflexion dans max_tokens : on la réduit au minimum
            // et on ne limite pas la sortie (la réponse est raccourcie ensuite par le bot).
            if (_cfg.AiDisableThinking) body["reasoning_effort"] = "low"; // "minimal" refusé par gemini-flash-latest (erreur 400)
        }
        else body["max_tokens"] = maxTokens;

        using var resp = await _http.PostAsJsonAsync(url, body, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);

        if (resp.StatusCode == HttpStatusCode.NotFound)
            throw new AiException(AiFailure.ModelMissing, $"adresse ou modèle introuvable ({url}) : {Shorten(text)}");
        if (!resp.IsSuccessStatusCode)
            throw new AiException(AiFailure.BadResponse, $"le serveur IA a répondu {(int)resp.StatusCode} : {Shorten(text)}");

        try
        {
            var json = JsonNode.Parse(text);
            return json?["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? "";
        }
        catch (JsonException)
        {
            throw new AiException(AiFailure.BadResponse, $"réponse illisible : {Shorten(text)}");
        }
    }

    private static string Shorten(string s) => s.Length > 300 ? s[..300] + "…" : s;

    /// <summary>Certains modèles écrivent leur « réflexion » entre balises : on la retire.</summary>
    private static string StripThinking(string s) => ThinkRegex().Replace(s, "");

    [GeneratedRegex(@"<think>.*?</think>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ThinkRegex();

    /// <summary>
    /// Remplace ce client (config IA rechargée à chaud) : attend la requête en cours, puis libère la connexion HTTP.
    /// </summary>
    public async Task RetireAsync()
    {
        await _oneAtATime.WaitAsync();
        try { _retired = true; }
        finally { _oneAtATime.Release(); }
        _http.Dispose();
    }

    public void Dispose()
    {
        _http.Dispose();
        _oneAtATime.Dispose();
    }
}
