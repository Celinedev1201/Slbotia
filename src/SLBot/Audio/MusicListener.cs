using System.Text;
using System.Text.RegularExpressions;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using SLBot.Config;
using SLBot.Util;
using Whisper.net;
using Whisper.net.Ggml;

namespace SLBot.Audio;

/// <summary>
/// « Oreille » d'Azazel. Trois sources possibles, une seule à la fois :
/// - "flux"   : le flux musical de la parcelle (adresse donnée par Second Life), lu directement ;
/// - "cable"  : le son de Firestorm envoyé dans le câble virtuel VB-CABLE ;
/// - "sortie" : la sortie son de Windows (sans VB-CABLE).
/// Le titre et l'artiste viennent des informations du flux de la parcelle (ICY StreamTitle), quelle que soit la source.
/// Les paroles sont transcrites par Whisper EN LOCAL, sur le processeur (la carte graphique reste à Firestorm).
/// Rien n'est enregistré sur le disque : seulement le dernier titre et les dernières paroles, en mémoire.
/// Ouverte à tous les bots, jamais à un personnage enfant.
/// </summary>
public sealed partial class MusicListener : IDisposable
{
    public static readonly string[] Sources = ["flux", "cable", "sortie"];

    private const int SampleRate = 16000;          // format attendu par Whisper : 16 kHz mono
    private const float SilenceRms = 0.004f;        // en dessous : on considère qu'aucune musique ne joue
    private static readonly TimeSpan Forget = TimeSpan.FromSeconds(75); // paroles oubliées après ce délai sans musique

    private readonly MusicSettings _s;
    private readonly object _lock = new();
    private readonly LinkedList<(DateTime at, string text)> _lyrics = new();
    private DateTime _lastSoundAt = DateTime.MinValue;
    private string _title = "";
    private string _station = "";
    private volatile string _parcelUrl = "";
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private string _state = "éteinte";
    private string _streamState = "";
    private string _source;

    private MusicListener(MusicSettings s)
    {
        _s = s;
        _source = s.Source;
    }

    public bool Running => _loop is { IsCompleted: false };
    public string Source => _source;

    private string SourceLabel => _source switch
    {
        "flux" => "flux de la parcelle",
        "sortie" => "sortie son de Windows",
        _ => $"câble virtuel « {_s.DeviceName} »",
    };

    /// <summary>Tous les bots, sauf un personnage enfant (Ulrich, Yulrick…).</summary>
    public static bool IsAllowed(BotConfig cfg)
    {
        if (cfg.MinorCharacter) return false;
        var names = string.Join(" ", cfg.CallNames.Append(cfg.DisplayName).Append(cfg.Folder)).ToLowerInvariant();
        return !(names.Contains("ulrich") || names.Contains("yulrick") || names.Contains("ulrick"));
    }

    /// <summary>Crée l'oreille si ce bot y a droit ; la démarre si musique.toml contient active = true.</summary>
    public static MusicListener? CreateFor(BotConfig cfg)
    {
        if (!IsAllowed(cfg)) return null;
        MusicSettings s;
        try { s = MusicSettings.Load(cfg.Folder); }
        catch (Exception ex) { Log.Warn($"musique.toml ignoré : {ex.Message}"); return null; }
        var listener = new MusicListener(s);
        if (s.ActiveAtStart) Log.Info(listener.Start());
        else Log.Info("Écoute de la musique prête mais éteinte (« !musique flux » ou « !musique cable » pour l'allumer).");
        return listener;
    }

    /// <summary>Adresse du flux musical de la parcelle où se trouve le bot (mise à jour par ParcelMusicWatcher).</summary>
    public void SetParcelUrl(string url)
    {
        url = (url ?? "").Trim();
        if (url == _parcelUrl) return;
        _parcelUrl = url;
        Log.Info(url.Length > 0 ? $"Musique : flux de la parcelle = {url}" : "Musique : pas de flux musical sur cette parcelle.");
    }

    public string ParcelUrl => _parcelUrl;

    public string Start(string? source = null)
    {
        if (!OperatingSystem.IsWindows()) return "L'écoute de la musique ne marche que sous Windows.";
        if (source is not null && source != _source)
        {
            if (Running) Stop();
            _source = source;
        }
        if (Running) return $"J'écoute déjà ({SourceLabel}).";
        _cts = new CancellationTokenSource();
        _state = "démarrage";
        lock (_lock) { _lyrics.Clear(); _title = ""; _station = ""; }
        var cts = _cts;
        _loop = Task.Run(() => RunAsync(cts));
        return $"J'écoute : {SourceLabel} (Whisper « {_s.Model} »). Les paroles arrivent après ~{_s.ChunkSeconds} s de musique.";
    }

    public string Stop()
    {
        if (!Running) return "Mon oreille est déjà éteinte.";
        _cts?.Cancel();
        try { _loop?.Wait(TimeSpan.FromSeconds(5)); } catch { /* arrêt */ }
        lock (_lock) { _lyrics.Clear(); _title = ""; _station = ""; }
        _state = "éteinte";
        return "J'éteins mon oreille : je n'entends plus la musique.";
    }

    /// <summary>Réponse à « !musique » sans argument.</summary>
    public string Status()
    {
        if (!Running) return $"Oreille éteinte. « !musique flux », « !musique cable » ou « !musique sortie » pour l'allumer. " +
                             $"Flux de la parcelle : {(_parcelUrl.Length > 0 ? _parcelUrl : "inconnu ou aucun")}.";
        var sb = new StringBuilder($"Oreille : {_state}, source : {SourceLabel}. ");
        if (_streamState.Length > 0) sb.Append($"Flux : {_streamState}. ");
        var title = Title();
        if (title.Length > 0) sb.Append($"Morceau : {title}. ");
        var heard = Heard();
        sb.Append(heard.Length > 0 ? heard : "Je n'entends pas de musique en ce moment.");
        return sb.ToString();
    }

    /// <summary>Section ajoutée à la consigne de l'IA (vide s'il n'y a pas de musique).</summary>
    public string PromptSection()
    {
        if (!Running) return "";
        var title = Title();
        var heard = Heard();
        if (title.Length == 0 && heard.Length == 0) return "";
        var sb = new StringBuilder("=== Musique qui passe autour de toi en ce moment ===\n");
        if (title.Length > 0) sb.Append($"- Morceau annoncé par la radio de la parcelle : « {title} »\n");
        if (heard.Length > 0) sb.Append($"- {heard}\n");
        sb.Append("- Tu peux y réagir si ça s'y prête, sans en parler à chaque réponse.");
        if (title.Length == 0) sb.Append(" N'invente ni titre ni artiste.");
        return sb.ToString();
    }

    private string Title()
    {
        lock (_lock)
        {
            if (_title.Length == 0) return "";
            return _station.Length > 0 && !_title.Contains(_station, StringComparison.OrdinalIgnoreCase)
                ? $"{_title} (radio {_station})" : _title;
        }
    }

    private string Heard()
    {
        var now = DateTime.UtcNow;
        lock (_lock)
        {
            if (now - _lastSoundAt > Forget) { _lyrics.Clear(); return ""; }
            while (_lyrics.Count > 0 && now - _lyrics.First!.Value.at > TimeSpan.FromSeconds(_s.MemorySeconds)) _lyrics.RemoveFirst();
            if (_lyrics.Count == 0) return "De la musique joue, sans paroles que tu comprennes.";
            var text = string.Join(" / ", _lyrics.Select(l => l.text));
            if (text.Length > _s.MaxChars) text = "…" + text[^_s.MaxChars..].TrimStart();
            return $"Paroles entendues (transcrites automatiquement, peut-être fausses) : « {text} »";
        }
    }

    // ───────────────────────────── boucle principale ─────────────────────────────

    private async Task RunAsync(CancellationTokenSource cts)
    {
        var ct = cts.Token;
        var sink = new SampleSink(SampleRate * _s.ChunkSeconds * 3);
        var tasks = new List<Task>();
        try
        {
            // Titre (et, pour la source « flux », le son) : flux de la parcelle.
            if (_source == "flux" || _s.TitleFromStream)
                tasks.Add(Task.Run(() => StreamLoopAsync(_source == "flux" ? sink : null, ct), ct));

            var modelPath = await EnsureModelAsync(ct);
            if (modelPath is null) return;

            using var factory = WhisperFactory.FromPath(modelPath, new WhisperFactoryOptions { UseGpu = false });
            var builder = factory.CreateBuilder()
                .WithThreads(_s.Threads)
                .WithNoSpeechThreshold(0.6f)
                .WithNoContext()
                .WithLanguage(_s.Language);
            await using var processor = builder.Build();

            IWaveIn? capture = null;
            if (_source != "flux")
            {
                capture = OpenCapture();
                if (capture is null) { _state = "erreur (périphérique introuvable)"; return; }
                var pipe = new Pipe(capture.WaveFormat, sink);
                capture.DataAvailable += (_, e) => pipe.Push(e.Buffer, e.BytesRecorded);
                capture.StartRecording();
                Log.Info($"Musique : écoute de « {SourceLabel} » ({capture.WaveFormat.SampleRate} Hz, {capture.WaveFormat.Channels} canaux).");
            }
            _state = "allumée";
            Log.Info($"Musique : Whisper « {_s.Model} » prêt sur le processeur ({_s.Threads} fils).");

            try
            {
                var chunkLen = SampleRate * _s.ChunkSeconds;
                while (!ct.IsCancellationRequested)
                {
                    var chunk = sink.TakeLatest(chunkLen);
                    if (chunk is null) { await Task.Delay(300, ct); continue; }
                    if (Rms(chunk) < SilenceRms) continue; // silence : rien à transcrire
                    lock (_lock) _lastSoundAt = DateTime.UtcNow;
                    var started = DateTime.UtcNow;
                    var text = await TranscribeAsync(processor, chunk, ct);
                    Log.Debug($"Musique : extrait transcrit en {(DateTime.UtcNow - started).TotalSeconds:0.0} s : {text}");
                    if (text.Length > 0) lock (_lock) _lyrics.AddLast((DateTime.UtcNow, text));
                }
            }
            finally
            {
                if (capture is not null)
                {
                    try { capture.StopRecording(); } catch { /* déjà arrêté */ }
                    capture.Dispose();
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _state = "erreur";
            Log.Error("Écoute de la musique arrêtée", ex);
        }
        finally
        {
            cts.Cancel(); // arrête aussi la lecture du flux
            try { await Task.WhenAll(tasks); } catch { /* arrêt */ }
            if (!_state.StartsWith("erreur")) _state = "éteinte";
            Log.Info("Musique : écoute arrêtée.");
        }
    }

    // ───────────────────────────── flux de la parcelle ─────────────────────────────

    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var h = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("SLBotIA/1.0");
        return h;
    }

    /// <summary>Lit le flux de la parcelle : titre (toujours) et son (si sink n'est pas null). Suit les changements de parcelle.</summary>
    private async Task StreamLoopAsync(SampleSink? sink, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var url = _parcelUrl;
            if (url.Length == 0)
            {
                _streamState = "aucun flux musical sur la parcelle (ou pas encore connu)";
                lock (_lock) { _title = ""; _station = ""; }
                await Task.Delay(5000, ct);
                continue;
            }
            using var urlCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var watch = Task.Run(async () =>
            {
                while (!urlCts.IsCancellationRequested && _parcelUrl == url) await Task.Delay(2000, urlCts.Token);
                urlCts.Cancel(); // la parcelle a changé de flux : on raccroche
            }, urlCts.Token);
            try
            {
                await ReadStreamAsync(url, sink, urlCts.Token);
                _streamState = "le flux s'est arrêté";
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { continue; } // nouvelle adresse
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                _streamState = $"illisible ({ex.Message})";
                Log.Warn($"Musique : flux {url} illisible : {ex.Message}");
            }
            finally { urlCts.Cancel(); }
            lock (_lock) _title = "";
            await Task.Delay(TimeSpan.FromSeconds(20), ct); // nouvel essai plus tard
        }
    }

    private async Task ReadStreamAsync(string url, SampleSink? sink, CancellationToken ct)
    {
        url = await ResolvePlaylistAsync(url, ct);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("Icy-MetaData", "1");
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        var metaInt = 0;
        if (Header(resp, "icy-metaint") is { } mi) int.TryParse(mi, out metaInt);
        var station = Header(resp, "icy-name") ?? "";
        lock (_lock) _station = station.Length > 60 ? "" : station.Trim();
        var type = resp.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
        var isMp3 = type is "audio/mpeg" or "audio/mp3" or "audio/mpeg3" || (type.Length == 0 && url.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase));

        await using var raw = await resp.Content.ReadAsStreamAsync(ct);
        await using var icy = new IcyStream(raw, metaInt, OnStreamTitle, ct);
        _streamState = metaInt > 0 ? "connecté" : "connecté (sans titre : le flux n'en envoie pas)";
        Log.Info($"Musique : connecté au flux ({(type.Length > 0 ? type : "type inconnu")}, " +
                 $"{(metaInt > 0 ? "avec titres" : "sans titres")}{(station.Length > 0 ? $", radio « {station} »" : "")}).");

        if (sink is not null && isMp3)
        {
            using var mpeg = new NLayer.MpegFile(icy);
            var pipe = new Pipe(WaveFormat.CreateIeeeFloatWaveFormat(mpeg.SampleRate, mpeg.Channels), sink);
            var buf = new float[mpeg.SampleRate * mpeg.Channels / 4];
            var bytes = new byte[buf.Length * 4];
            while (!ct.IsCancellationRequested)
            {
                var n = mpeg.ReadSamples(buf, 0, buf.Length);
                if (n <= 0) break;
                Buffer.BlockCopy(buf, 0, bytes, 0, n * 4);
                pipe.Push(bytes, n * 4);
            }
            return;
        }

        if (sink is not null)
        {
            _streamState = $"connecté, mais format « {type} » non pris en charge pour les paroles (seulement MP3) : essaie « !musique cable »";
            Log.Warn($"Musique : le flux est au format « {type} » : je lis le titre, mais pas les paroles (MP3 seulement).");
        }
        // Titre seulement : on lit le flux sans le décoder.
        var discard = new byte[16 * 1024];
        while (await icy.ReadAsync(discard, ct) > 0) { }
    }

    private void OnStreamTitle(string title)
    {
        title = title.Trim().Trim('-', ' ');
        lock (_lock)
        {
            if (title == _title) return;
            _title = title;
        }
        if (title.Length > 0) Log.Info($"Musique : morceau en cours = {title}");
    }

    private static string? Header(HttpResponseMessage r, string name) =>
        r.Headers.TryGetValues(name, out var v) || r.Content.Headers.TryGetValues(name, out v) ? v.FirstOrDefault() : null;

    /// <summary>Les adresses .pls / .m3u sont des listes : on prend le premier flux qu'elles contiennent.</summary>
    private static async Task<string> ResolvePlaylistAsync(string url, CancellationToken ct)
    {
        var path = url.Split('?')[0].ToLowerInvariant();
        if (!(path.EndsWith(".pls") || path.EndsWith(".m3u") || path.EndsWith(".m3u8"))) return url;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var text = await Http.GetStringAsync(url, timeout.Token);
        var m = PlaylistUrlRegex().Match(text);
        if (!m.Success) throw new InvalidDataException("liste de lecture sans adresse de flux");
        return m.Groups[1].Value.Trim();
    }

    // ───────────────────────────── transcription ─────────────────────────────

    private static async Task<string> TranscribeAsync(WhisperProcessor processor, float[] samples, CancellationToken ct)
    {
        var parts = new List<string>();
        await foreach (var seg in processor.ProcessAsync(samples, ct))
        {
            if (seg.Probability < 0.35f) continue; // Whisper hésite trop : sans doute de la musique sans voix
            var t = Clean(seg.Text);
            if (t.Length > 0) parts.Add(t);
        }
        var all = string.Join(" ", parts).Trim();
        // Musique sans voix : Whisper répète parfois la même phrase en boucle.
        return RepeatedRegex().IsMatch(all) ? "" : all;
    }

    /// <summary>Retire les notes de musique, crochets et « hallucinations » connues de Whisper.</summary>
    internal static string Clean(string raw)
    {
        var t = BracketRegex().Replace(raw, " ");
        t = t.Replace("♪", " ").Replace("♫", " ").Replace("*", " ");
        t = SpaceRegex().Replace(t, " ").Trim(' ', '-', '.', ',');
        if (t.Length < 3) return "";
        if (HallucinationRegex().IsMatch(t)) return "";
        return t;
    }

    private static float Rms(float[] s)
    {
        double sum = 0;
        foreach (var v in s) sum += v * v;
        return (float)Math.Sqrt(sum / s.Length);
    }

    private IWaveIn? OpenCapture()
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var en = new MMDeviceEnumerator();
        if (_source == "sortie")
            return new WasapiLoopbackCapture(en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia));

        var devices = en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).ToList();
        var dev = devices.FirstOrDefault(d => d.FriendlyName.Contains(_s.DeviceName, StringComparison.OrdinalIgnoreCase));
        if (dev is null)
        {
            Log.Error($"Musique : périphérique d'enregistrement « {_s.DeviceName} » introuvable. " +
                      "VB-CABLE est-il installé (et le PC redémarré) ? Périphériques trouvés : " +
                      (devices.Count == 0 ? "aucun" : string.Join(", ", devices.Select(d => $"« {d.FriendlyName} »"))));
            return null;
        }
        return new WasapiCapture(dev) { ShareMode = AudioClientShareMode.Shared };
    }

    /// <summary>Télécharge le modèle Whisper la première fois (dans SLBotIA\modeles-whisper).</summary>
    private async Task<string?> EnsureModelAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(_s.ModelFolder);
        var path = Path.Combine(_s.ModelFolder, $"ggml-{_s.Model}.bin");
        if (File.Exists(path)) return path;

        _state = "téléchargement du modèle";
        Log.Info($"Musique : premier lancement, téléchargement du modèle Whisper « {_s.Model} » dans {_s.ModelFolder} " +
                 "(une seule fois, de 75 à 470 Mo selon le modèle)…");
        var tmp = path + ".part";
        try
        {
            await using (var src = await WhisperGgmlDownloader.Default.GetGgmlModelAsync(_s.GgmlType, QuantizationType.NoQuantization, ct))
            await using (var dst = File.Create(tmp))
                await src.CopyToAsync(dst, ct);
            File.Move(tmp, path, overwrite: true);
            Log.Info("Musique : modèle Whisper téléchargé.");
            return path;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _state = "erreur (téléchargement du modèle)";
            Log.Error("Musique : téléchargement du modèle Whisper impossible", ex);
            try { File.Delete(tmp); } catch { }
            return null;
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        try { _loop?.Wait(TimeSpan.FromSeconds(5)); } catch { }
        _cts?.Dispose();
    }

    [GeneratedRegex(@"[\[\(][^\]\)]*[\]\)]")]
    private static partial Regex BracketRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRegex();

    [GeneratedRegex(@"sous-titr|amara\.org|merci d'avoir regard|thank you for watching|thanks for watching|subscribe|abonnez-vous|^musique$|^music$|^applause$",
        RegexOptions.IgnoreCase)]
    private static partial Regex HallucinationRegex();

    [GeneratedRegex(@"^(.{4,60}?)(?:\W+\1){3,}", RegexOptions.IgnoreCase)]
    private static partial Regex RepeatedRegex();

    [GeneratedRegex(@"(?im)^(?:File\d+\s*=\s*)?(https?://\S+)\s*$")]
    private static partial Regex PlaylistUrlRegex();
}

/// <summary>Réglages facultatifs, lus dans bots\Azazel\musique.toml (section [musique]).</summary>
public sealed class MusicSettings
{
    public bool ActiveAtStart { get; init; }
    public string Source { get; init; } = "flux";
    public bool TitleFromStream { get; init; } = true;
    public string DeviceName { get; init; } = "CABLE Output";
    public string Model { get; init; } = "base";
    public string Language { get; init; } = "auto";
    public int Threads { get; init; } = 4;
    public int ChunkSeconds { get; init; } = 15;
    public int MemorySeconds { get; init; } = 60;
    public int MaxChars { get; init; } = 300;
    public required string ModelFolder { get; init; }

    public GgmlType GgmlType => Model switch
    {
        "tiny" => GgmlType.Tiny,
        "small" => GgmlType.Small,
        _ => GgmlType.Base,
    };

    public static MusicSettings Load(string botFolder)
    {
        var root = Path.GetFullPath(Path.Combine(botFolder, "..", ".."));
        var modelFolder = Path.Combine(root, "modeles-whisper");
        var path = Path.Combine(botFolder, "musique.toml");
        if (!File.Exists(path)) return new MusicSettings { ModelFolder = modelFolder };

        var d = MiniToml.Parse(File.ReadAllText(path), "musique.toml");
        string S(string k, string def) => d.TryGetValue("musique." + k, out var v) ? (Convert.ToString(v) ?? def).Trim() : def;
        int N(string k, int def, int min, int max) =>
            Math.Clamp(d.TryGetValue("musique." + k, out var v) && v is long l ? (int)l : def, min, max);
        bool B(string k, bool def) => d.TryGetValue("musique." + k, out var v) && v is bool b ? b : def;

        var source = S("source", "flux").ToLowerInvariant();
        if (!MusicListener.Sources.Contains(source))
            throw new FormatException("source doit valoir \"flux\", \"cable\" ou \"sortie\".");
        var model = S("modele", "base").ToLowerInvariant();
        if (model is not ("tiny" or "base" or "small"))
            throw new FormatException("modele doit valoir \"tiny\", \"base\" ou \"small\".");

        return new MusicSettings
        {
            ActiveAtStart = B("active", false),
            Source = source,
            TitleFromStream = B("titre_du_flux", true),
            DeviceName = S("peripherique", "CABLE Output"),
            Model = model,
            Language = S("langue", "auto").ToLowerInvariant(),
            Threads = N("fils_processeur", 4, 1, 16),
            ChunkSeconds = N("duree_extrait_secondes", 15, 5, 30),
            MemorySeconds = N("garder_paroles_secondes", 60, 15, 600),
            MaxChars = N("longueur_max_paroles", 300, 80, 1500),
            ModelFolder = modelFolder,
        };
    }
}
