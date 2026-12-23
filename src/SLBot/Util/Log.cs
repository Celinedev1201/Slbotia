using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace SLBot.Util;

/// <summary>
/// Journal du bot : écrit dans la console et dans logs/bot-AAAA-MM-JJ.log.
/// Tout passe par un filtre qui masque mot de passe, identifiants de session,
/// adresses de « capabilities » (qui donnent accès au compte) et clés d'API.
/// </summary>
public static partial class Log
{
    private static readonly object Sync = new();
    private static readonly ConcurrentDictionary<string, byte> Secrets = new();
    private static string? _folder;
    private static string _botName = "bot";

    public static void Init(string folder, string botName)
    {
        _folder = folder;
        _botName = botName;
        Directory.CreateDirectory(folder);
    }

    /// <summary>Ajoute une valeur à masquer partout (mot de passe, session...).</summary>
    public static void AddSecret(string? value)
    {
        if (!string.IsNullOrEmpty(value) && value.Length >= 4)
            Secrets[value] = 0;
    }

    public static void Info(string msg) => Write("INFO ", msg);
    public static void Warn(string msg) => Write("ALERTE", msg);
    public static void Error(string msg) => Write("ERREUR", msg);
    public static void Error(string msg, Exception ex) => Write("ERREUR", $"{msg} : {ex.GetType().Name} — {ex.Message}");
    public static void Chat(string msg) => Write("CHAT ", msg);
    public static void Debug(string msg) => Write("DEBUG", msg, consoleToo: false);

    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var s = text;
        foreach (var secret in Secrets.Keys)
            s = s.Replace(secret, "[masqué]", StringComparison.Ordinal);
        s = CapUrlRegex().Replace(s, "[adresse-cap-masquée]");
        s = Md5PassRegex().Replace(s, "[masqué]");
        s = BearerRegex().Replace(s, "Bearer [masqué]");
        s = KeyValueSecretRegex().Replace(s, m => $"{m.Groups[1].Value}[masqué]");
        return s;
    }

    private static void Write(string level, string msg, bool consoleToo = true)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {Redact(msg)}";
        lock (Sync)
        {
            if (consoleToo) Console.WriteLine(line);
            if (_folder is null) return;
            try
            {
                var file = Path.Combine(_folder, $"{_botName}-{DateTime.Now:yyyy-MM-dd}.log");
                File.AppendAllText(file, line + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // Un disque plein ne doit pas faire tomber le bot.
            }
        }
    }

    // Adresses de capabilities : https://simXXXX.agni.lindenlab.com:12043/cap/<uuid>
    [GeneratedRegex(@"https?://[^\s""'<>]+/cap/[0-9a-fA-F\-]{8,}[^\s""'<>]*")]
    private static partial Regex CapUrlRegex();

    // Mot de passe haché au format du viewer : $1$ + 32 caractères hexadécimaux
    [GeneratedRegex(@"\$1\$[0-9a-fA-F]{32}")]
    private static partial Regex Md5PassRegex();

    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9\-_\.]+")]
    private static partial Regex BearerRegex();

    [GeneratedRegex(@"((?:session_id|secure_session_id|passwd|password|mfa_hash|token|api_key)\s*[=:]\s*""?)[^\s"",;]+", RegexOptions.IgnoreCase)]
    private static partial Regex KeyValueSecretRegex();
}

/// <summary>Redirige les messages internes de LibreMetaverse vers notre journal filtré.</summary>
public sealed class RedactingLoggerProvider : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new RedactingLogger();
    public void Dispose() { }

    private sealed class RedactingLogger : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var msg = "[bibliothèque] " + formatter(state, exception);
            if (exception is not null) msg += $" ({exception.GetType().Name}: {exception.Message})";
            if (logLevel >= LogLevel.Error) SLBot.Util.Log.Error(msg);
            else SLBot.Util.Log.Warn(msg);
        }
    }
}
