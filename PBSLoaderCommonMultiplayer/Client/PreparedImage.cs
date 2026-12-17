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
        byte[]? _encoded;

        PreparedImage(DecodedTexture? decoded, byte[]? encoded)
        {
            _decoded = decoded;
            _encoded = encoded;
        }

        /// <summary>Roda fora da thread principal. Null se a imagem passar do teto de decodificação: ela fica de fora.</summary>
        internal static PreparedImage? Prepare(byte[] encoded, int maxSide)
        {
            try
            {
                return new PreparedImage(TextureDecoder.Decode(encoded, maxSide), null);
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
                return new PreparedImage(null, encoded);
            }
        }

        /// <summary>Thread principal, uma vez só: depois os pixels são soltos. Null se nem o Unity conseguir ler a imagem.</summary>
        internal Texture2D? CreateTexture()
        {
            DecodedTexture? decoded = _decoded;
            byte[]? encoded = _encoded;
            _decoded = null;
            _encoded = null;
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
        static Texture2D Upload(DecodedTexture decoded)
        {
            var texture = new Texture2D(decoded.Width, decoded.Height, TextureFormat.RGBA32, true, false);
            texture.hideFlags = HideFlags.DontUnloadUnusedAsset;
            GCHandle pinned = GCHandle.Alloc(decoded.Chain, GCHandleType.Pinned);
            bool loaded;
            try
            {
                loaded = texture.LoadRawTextureDataImpl(pinned.AddrOfPinnedObject(), decoded.Chain.Length);
            }
            finally
            {
                pinned.Free();
            }
            if (!loaded) texture.LoadRawTextureData((Il2CppStructArray<byte>)decoded.Chain);
            texture.Apply(false, true);
            return texture;
        }
    }
}
