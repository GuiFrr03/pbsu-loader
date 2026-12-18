using System;
using System.Runtime.InteropServices;
using System.Threading;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Imagem de pintura ou letreiro já decodificada numa thread de trabalho; na principal sobra só o envio à placa de vídeo.
    /// Se a decodificação falhar, guarda o arquivo para o <c>LoadImage</c> do Unity, que aceita mais variações de PNG.
    /// </summary>
    internal sealed class PreparedImage
    {
        static int _loggedFallback;
        static int _loggedRejected;

        DecodedTexture? _decoded;
        EncodedTexture? _compressed;
        byte[]? _encoded;

        PreparedImage(DecodedTexture? decoded, EncodedTexture? compressed, byte[]? encoded)
        {
            _decoded = decoded;
            _compressed = compressed;
            _encoded = encoded;
        }

        /// <summary>
        /// Roda fora da thread principal. Null se a imagem passar do teto de decodificação: ela fica de fora. Com
        /// <paramref name="compress"/>, sai em DXT: uma pintura 2048² com mipmaps vai à placa de vídeo com 3 a 6 MB em vez
        /// de 22 MB, e o envio deixa de travar o quadro. Letreiro fica em RGBA, porque o DXT borra o texto miúdo do LED.
        /// </summary>
        internal static PreparedImage? Prepare(byte[] encoded, int maxSide, bool compress = false)
        {
            try
            {
                return compress
                    ? new PreparedImage(null, TextureDecoder.DecodeCompressed(encoded, maxSide), null)
                    : new PreparedImage(TextureDecoder.Decode(encoded, maxSide), null, null);
            }
            catch (ContentRejectedException e)
            {
                if (Interlocked.Exchange(ref _loggedRejected, 1) == 0)
                    MelonLogger.Warning($"[Multiplayer] imagem ignorada: {e.Message}");
                return null;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // Inclui a falta do StbImageSharp.dll em UserLibs: o mod segue funcionando, só volta a decodificar na thread principal.
                if (Interlocked.Exchange(ref _loggedFallback, 1) == 0)
                    MelonLogger.Warning($"[Multiplayer] imagem decodificada na thread principal ({e.GetType().Name}: {e.Message})");
                return new PreparedImage(null, null, encoded);
            }
        }

        /// <summary>Thread principal, uma vez só: depois os pixels são soltos. Null se nem o Unity conseguir ler a imagem.</summary>
        internal Texture2D? CreateTexture()
        {
            DecodedTexture? decoded = _decoded;
            EncodedTexture? compressed = _compressed;
            byte[]? encoded = _encoded;
            _decoded = null;
            _compressed = null;
            _encoded = null;
            if (compressed != null) return Upload(compressed);
            if (decoded != null) return Upload(decoded);
            if (encoded == null) return null;
            var fallback = new Texture2D(2, 2, TextureFormat.RGBA32, true);
            fallback.hideFlags = HideFlags.DontUnloadUnusedAsset;
            if (ImageConversion.LoadImage(fallback, encoded, true)) return fallback;
            UnityEngine.Object.Destroy(fallback);
            return null;
        }

        // A conversão para Il2CppStructArray criaria um array do tamanho da cadeia (22 MB numa 2048²) no heap do Il2Cpp,
        // e alocações desse porte disparam o GC do jogo; com a memória fixada o Unity copia direto do array do .NET.
        static Texture2D Upload(DecodedTexture decoded) =>
            Upload(new Texture2D(decoded.Width, decoded.Height, TextureFormat.RGBA32, true, false), decoded.Chain);

        // O codificador sempre entrega a cadeia inteira de mipmaps, que é a única que o construtor do jogo aceita.
        static Texture2D Upload(EncodedTexture compressed)
        {
            TextureFormat format = compressed.Codec == TextureCodec.Dxt1 ? TextureFormat.DXT1 : TextureFormat.DXT5;
            var texture = Upload(new Texture2D(compressed.Width, compressed.Height, format, true, false), compressed.Chain);
            texture.filterMode = FilterMode.Trilinear;
            return texture;
        }

        static Texture2D Upload(Texture2D texture, byte[] chain)
        {
            texture.hideFlags = HideFlags.DontUnloadUnusedAsset;
            GCHandle pinned = GCHandle.Alloc(chain, GCHandleType.Pinned);
            bool loaded;
            try
            {
                loaded = texture.LoadRawTextureDataImpl(pinned.AddrOfPinnedObject(), chain.Length);
            }
            finally
            {
                pinned.Free();
            }
            if (!loaded) texture.LoadRawTextureData((Il2CppStructArray<byte>)chain);
            texture.Apply(false, true);
            return texture;
        }
    }
}
