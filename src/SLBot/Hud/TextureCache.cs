using System.Collections.Concurrent;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using LibreMetaverse;
using LibreMetaverse.Imaging;
using SLBot.Util;

namespace SLBot.Hud;

/// <summary>
/// Textures des prims du HUD : téléchargement (AssetManager.RequestImageAsync), décodage J2K
/// (AssetTexture.Decode, via CoreJ2K), écriture en PNG dans un cache disque indexé par UUID.
/// Une texture n'est demandée qu'une fois : les appels simultanés attendent la même tâche.
/// Si le serveur refuse une texture, ObtenirAsync renvoie null et la page affiche la couleur de repli.
/// </summary>
public sealed class TextureCache
{
    private static readonly TimeSpan Delai = TimeSpan.FromSeconds(25);

    private readonly string _dossier;
    private readonly ConcurrentDictionary<UUID, Task<string?>> _enCours = new();
    private readonly SemaphoreSlim _limite = new(4, 4);

    public TextureCache(string dossier)
    {
        _dossier = dossier;
        Directory.CreateDirectory(dossier);
    }

    public string Chemin(UUID id) => Path.Combine(_dossier, id.ToString() + ".png");

    /// <summary>Chemin du PNG prêt à servir, ou null si la texture n'a pas pu être obtenue.</summary>
    public async Task<string?> ObtenirAsync(GridClient client, UUID id, CancellationToken ct)
    {
        var chemin = Chemin(id);
        if (File.Exists(chemin)) return chemin;

        var tache = _enCours.GetOrAdd(id, _ => TelechargerAsync(client, id, chemin));
        try
        {
            return await tache.WaitAsync(ct);
        }
        finally
        {
            if (tache.IsCompleted)
                _enCours.TryRemove(new KeyValuePair<UUID, Task<string?>>(id, tache));
        }
    }

    private async Task<string?> TelechargerAsync(GridClient client, UUID id, string chemin)
    {
        await _limite.WaitAsync();
        try
        {
            using var cts = new CancellationTokenSource(Delai);
            var texture = await client.Assets.RequestImageAsync(id, ImageType.Normal, cts.Token);
            if (texture is null || texture.AssetData is null || texture.AssetData.Length == 0)
            {
                Log.Warn($"HUD : texture {id} non reçue (permissions ou serveur).");
                return null;
            }
            if (!texture.Decode() || texture.Image is null)
            {
                Log.Warn($"HUD : texture {id} non décodée (J2K).");
                return null;
            }

            var png = PngEcrivain.Encoder(texture.Image);
            var tmp = chemin + ".tmp";
            await File.WriteAllBytesAsync(tmp, png);
            File.Move(tmp, chemin, overwrite: true);
            return chemin;
        }
        catch (Exception ex)
        {
            Log.Warn($"HUD : texture {id} : {ex.GetType().Name} — {ex.Message}");
            return null;
        }
        finally
        {
            _limite.Release();
        }
    }
}

/// <summary>Encodeur PNG minimal (RGBA 8 bits, sans entrelacement), sans dépendance extérieure.</summary>
internal static class PngEcrivain
{
    private static readonly uint[] Table = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++)
            c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    public static byte[] Encoder(ManagedImage img)
    {
        var w = img.Width;
        var h = img.Height;
        var stride = 1 + w * 4;
        var brut = new byte[h * stride];
        var alpha = img.Alpha;
        var alphaValide = alpha is not null && alpha.Length >= w * h;

        for (var y = 0; y < h; y++)
        {
            var ligne = y * stride; // octet de filtre 0 (aucun) en tête de ligne
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                var o = ligne + 1 + x * 4;
                brut[o] = img.Red[i];
                brut[o + 1] = img.Green[i];
                brut[o + 2] = img.Blue[i];
                brut[o + 3] = alphaValide ? alpha![i] : (byte)255;
            }
        }

        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(0, 4), (uint)w);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4, 4), (uint)h);
        ihdr[8] = 8;  // profondeur
        ihdr[9] = 6;  // RGBA
        Morceau(ms, "IHDR", ihdr);

        using (var zlib = new MemoryStream())
        {
            using (var z = new ZLibStream(zlib, CompressionLevel.Fastest, leaveOpen: true))
                z.Write(brut);
            Morceau(ms, "IDAT", zlib.ToArray());
        }
        Morceau(ms, "IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

    private static void Morceau(Stream s, string type, byte[] data)
    {
        var t = Encoding.ASCII.GetBytes(type);
        Span<byte> longueur = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(longueur, (uint)data.Length);
        s.Write(longueur);
        s.Write(t);
        s.Write(data);

        var crc = ~Calculer(Calculer(0xFFFFFFFFu, t), data);
        Span<byte> c = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(c, crc);
        s.Write(c);
    }

    private static uint Calculer(uint crc, byte[] octets)
    {
        foreach (var b in octets)
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }
}
