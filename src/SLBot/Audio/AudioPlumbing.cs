using System.Text;
using System.Text.RegularExpressions;
using LibreMetaverse;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using SLBot.Sl;
using SLBot.Util;

namespace SLBot.Audio;

/// <summary>Réserve de son déjà converti en 16 kHz mono ; on n'en garde que les dernières secondes (« en direct »).</summary>
internal sealed class SampleSink(int maxSamples)
{
    private readonly object _lock = new();
    private float[] _buf = new float[maxSamples];
    private int _count;

    public void Add(float[] data, int n)
    {
        lock (_lock)
        {
            if (n >= _buf.Length) { Array.Copy(data, n - _buf.Length, _buf, 0, _buf.Length); _count = _buf.Length; return; }
            var overflow = _count + n - _buf.Length;
            if (overflow > 0) // trop de retard : on jette le plus ancien
            {
                Array.Copy(_buf, overflow, _buf, 0, _count - overflow);
                _count -= overflow;
            }
            Array.Copy(data, 0, _buf, _count, n);
            _count += n;
        }
    }

    /// <summary>Renvoie les <paramref name="n"/> derniers échantillons et vide la réserve, ou null s'il n'y en a pas assez.</summary>
    public float[]? TakeLatest(int n)
    {
        lock (_lock)
        {
            if (_count < n) return null;
            var r = new float[n];
            Array.Copy(_buf, _count - n, r, 0, n);
            _count = 0;
            return r;
        }
    }
}

/// <summary>Convertit n'importe quel son (format Windows ou flux décodé) en 16 kHz mono pour Whisper.</summary>
internal sealed class Pipe
{
    private readonly BufferedWaveProvider _buffered;
    private readonly ISampleProvider _chain;
    private readonly SampleSink _sink;
    private readonly float[] _tmp = new float[8192];

    public Pipe(WaveFormat format, SampleSink sink)
    {
        _sink = sink;
        _buffered = new BufferedWaveProvider(format)
        {
            BufferDuration = TimeSpan.FromSeconds(10),
            DiscardOnBufferOverflow = true,
            ReadFully = false,
        };
        ISampleProvider chain = new Downmix(_buffered.ToSampleProvider());
        if (chain.WaveFormat.SampleRate != 16000) chain = new WdlResamplingSampleProvider(chain, 16000);
        _chain = chain;
    }

    public void Push(byte[] data, int count)
    {
        if (count <= 0) return;
        _buffered.AddSamples(data, 0, count);
        int n;
        while ((n = _chain.Read(_tmp, 0, _tmp.Length)) > 0) _sink.Add(_tmp, n);
    }

    /// <summary>Mélange tous les canaux en un seul (mono).</summary>
    private sealed class Downmix(ISampleProvider src) : ISampleProvider
    {
        private float[] _buf = [];
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(src.WaveFormat.SampleRate, 1);

        public int Read(float[] buffer, int offset, int count)
        {
            var ch = src.WaveFormat.Channels;
            if (ch == 1) return src.Read(buffer, offset, count);
            var need = count * ch;
            if (_buf.Length < need) _buf = new float[need];
            var got = src.Read(_buf, 0, need);
            var frames = got / ch;
            for (var f = 0; f < frames; f++)
            {
                float sum = 0;
                for (var c = 0; c < ch; c++) sum += _buf[f * ch + c];
                buffer[offset + f] = sum / ch;
            }
            return frames;
        }
    }
}

/// <summary>
/// Flux « Shoutcast/Icecast » : quand on demande « Icy-MetaData: 1 », le serveur glisse tous les
/// « icy-metaint » octets un petit bloc de texte (StreamTitle='Artiste - Titre';). Ce flux le retire
/// et ne laisse passer que le son ; chaque titre trouvé est transmis à <c>onTitle</c>.
/// </summary>
internal sealed partial class IcyStream(Stream inner, int metaInt, Action<string> onTitle, CancellationToken ct) : Stream
{
    private int _untilMeta = metaInt;
    private long _position; // octets de son déjà lus (NLayer en a besoin)

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var tmp = new byte[buffer.Length];
        var n = ReadAsync(tmp.AsMemory(), ct).AsTask().GetAwaiter().GetResult();
        tmp.AsSpan(0, n).CopyTo(buffer);
        return n;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
    {
        if (buffer.Length == 0) return 0;
        if (metaInt <= 0)
        {
            var r = await inner.ReadAsync(buffer, token);
            _position += r;
            return r;
        }
        if (_untilMeta == 0)
        {
            await ReadMetadataAsync(token);
            _untilMeta = metaInt;
        }
        var n = await inner.ReadAsync(buffer[..Math.Min(buffer.Length, _untilMeta)], token);
        _untilMeta -= n;
        _position += n;
        return n;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
        ReadAsync(buffer.AsMemory(offset, count), token).AsTask();

    private async Task ReadMetadataAsync(CancellationToken token)
    {
        var lenByte = new byte[1];
        if (await inner.ReadAsync(lenByte, token) == 0) return;
        var len = lenByte[0] * 16;
        if (len == 0) return; // pas de changement de titre
        var meta = new byte[len];
        await inner.ReadExactlyAsync(meta, token);
        var title = ParseTitle(meta);
        if (title is not null) onTitle(title);
    }

    /// <summary>Extrait « Artiste - Titre » de StreamTitle='…'; (UTF-8, sinon Latin-1).</summary>
    internal static string? ParseTitle(byte[] meta)
    {
        var end = Array.IndexOf(meta, (byte)0);
        var bytes = end >= 0 ? meta.AsSpan(0, end) : meta.AsSpan();
        string text;
        try { text = new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { text = Encoding.Latin1.GetString(bytes); }
        var m = TitleRegex().Match(text);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    [GeneratedRegex(@"StreamTitle='(.*?)';", RegexOptions.Singleline)]
    private static partial Regex TitleRegex();

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => _position; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>
/// Demande régulièrement au simulateur les propriétés de la parcelle où se tient le bot,
/// pour connaître l'adresse de son flux musical (Parcel.MusicURL). Ne fait rien d'autre.
/// </summary>
internal static class ParcelMusicWatcher
{
    private const int SequenceId = 770_431; // numéro arbitraire pour reconnaître nos réponses

    public static async Task RunAsync(SlSession session, MusicListener music, CancellationToken ct)
    {
        var client = session.Client;
        void OnProps(object? sender, ParcelPropertiesEventArgs e)
        {
            if (e.SequenceID != SequenceId || e.Simulator != client.Network.CurrentSim) return;
            if (e.Result == ParcelResult.NoData) return;
            music.SetParcelUrl(e.Parcel.MusicURL ?? "");
        }
        client.Parcels.ParcelProperties += OnProps;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // Seulement quand l'oreille est allumée : sinon aucune demande au simulateur.
                if (music.Running && client.Network.Connected && client.Network.CurrentSim is { } sim)
                {
                    var p = client.Self.SimPosition;
                    var x = Math.Clamp((int)(p.X / 4f), 0, 63);
                    var y = Math.Clamp((int)(p.Y / 4f), 0, 63);
                    try { client.Parcels.RequestParcelProperties(sim, (y + 1) * 4f, (x + 1) * 4f, y * 4f, x * 4f, SequenceId, false); }
                    catch (Exception ex) { Log.Debug($"Musique : demande de parcelle impossible : {ex.Message}"); }
                    await Task.Delay(TimeSpan.FromSeconds(30), ct);
                }
                else await Task.Delay(TimeSpan.FromSeconds(3), ct);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            client.Parcels.ParcelProperties -= OnProps;
        }
    }
}
