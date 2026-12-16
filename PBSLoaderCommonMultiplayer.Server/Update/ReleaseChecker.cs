using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using PBSLoaderCommonMultiplayer.Protocol;

namespace PBSLoaderCommonMultiplayer.Server.Update
{
    /// <summary>
    /// Procura a release mais nova, baixa o envelope e o zip, confere assinatura, versão, tamanho e SHA-256 e deixa os
    /// arquivos prontos em <c>atualizacao/&lt;versão&gt;</c>. Nada aqui troca a instalação: isso é do
    /// <see cref="UpdateInstaller"/>.
    /// </summary>
    internal sealed class ReleaseChecker : IDisposable
    {
        public static readonly Uri DefaultReleasesUrl = new("https://api.github.com/repos/Sebola3461/pbsu-loader/releases?per_page=100");
        static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(5);

        readonly HttpClient _http;
        readonly UpdateLayout _layout;
        readonly Version _current;
        readonly byte[] _trustedKey;
        readonly Uri _releasesUrl;
        readonly Action<string> _info;
        readonly Action<string> _warn;
        readonly Func<DateTime> _utcNow;

        public ReleaseChecker(UpdateLayout layout, Version current, byte[] trustedKey, Uri releasesUrl, Action<string> info, Action<string> warn,
            Func<DateTime> utcNow, HttpMessageHandler? handler = null)
        {
            _layout = layout;
            _current = current;
            _trustedKey = trustedKey;
            _releasesUrl = releasesUrl;
            _info = info;
            _warn = warn;
            _utcNow = utcNow;
            _http = handler != null ? new HttpClient(handler, disposeHandler: true) : new HttpClient();
            _http.Timeout = RequestTimeout;
            _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(ReleaseManifest.ProductName, ReleaseManifest.Format(current)));
        }

        /// <summary>Versão pronta para trocar, ou null (sem novidade ou falha, já registrada no log).</summary>
        public async Task<Version?> CheckAsync(CancellationToken cancel)
        {
            try
            {
                return await FetchAndStageAsync(cancel).ConfigureAwait(false);
            }
            catch (ReleaseRejectedException e)
            {
                _warn("[Atualização] release ignorada: " + e.Message);
                if (e.Refused is Version refused) _layout.Refuse(refused);
            }
            catch (Exception e) when (!cancel.IsCancellationRequested
                && e is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
            {
                _warn("[Atualização] não deu para procurar versão nova: " + e.Message);
            }
            return null;
        }

        async Task<Version?> FetchAndStageAsync(CancellationToken cancel)
        {
            byte[] list = await GetAsync(_releasesUrl, ReleaseSelector.MaxListBytes, cancel, github: true).ConfigureAwait(false);
            if (ReleaseSelector.Newest(list, _current) is not ReleaseCandidate candidate) return null;
            string version = ReleaseManifest.Format(candidate.Version);
            if (_layout.Refused().Contains(candidate.Version))
            {
                _info($"[Atualização] versão {version} já foi desfeita aqui antes; ignorada até sair outra.");
                return null;
            }
            if (Directory.Exists(_layout.StagedFolder(candidate.Version))) return candidate.Version;

            byte[] envelope = await GetAsync(candidate.EnvelopeUrl, ReleaseManifest.MaxEnvelopeBytes, cancel).ConfigureAwait(false);
            ReleaseManifest manifest = ReleaseEnvelope.Open(envelope, _trustedKey, out string reason)
                ?? throw new ReleaseRejectedException($"{version}: {reason}");
            if (manifest.Version != candidate.Version)
                throw new ReleaseRejectedException($"{version}: o envelope assinado é da versão {ReleaseManifest.Format(manifest.Version)}", candidate.Version);

            byte[] zip = await GetAsync(candidate.ZipUrl, manifest.Size, cancel).ConfigureAwait(false);
            if (zip.Length != manifest.Size)
                throw new ReleaseRejectedException($"{version}: o zip tem {zip.Length} bytes, o manifesto diz {manifest.Size}", candidate.Version);
            if (Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant() != manifest.Sha256)
                throw new ReleaseRejectedException($"{version}: SHA-256 do zip não confere com o manifesto assinado", candidate.Version);
            if (manifest.Protocol != ProtocolLimits.Version)
                _warn($"[Atualização] a versão {version} usa o protocolo {manifest.Protocol} (este usa {ProtocolLimits.Version}): depois da troca, quem estiver com o mod antigo só entra depois de atualizar o mod.");

            Stage(candidate.Version, zip);
            _layout.AppendHistory(_utcNow(), "baixada", _current, candidate.Version);
            _info($"[Atualização] versão {version} baixada e conferida (assinatura e SHA-256).");
            return candidate.Version;
        }

        void Stage(Version version, byte[] zip)
        {
            string partial = _layout.PartialFolder(version);
            if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true);
            if (!ReleaseArchive.Extract(zip, partial, out string reason))
            {
                Directory.Delete(partial, recursive: true);
                throw new ReleaseRejectedException($"{ReleaseManifest.Format(version)}: {reason}", version);
            }
            Directory.Move(partial, _layout.StagedFolder(version));
        }

        async Task<byte[]> GetAsync(Uri url, long maxBytes, CancellationToken cancel, bool github = false)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (github) request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"{url.Host} respondeu {(int)response.StatusCode}");
            if (response.Content.Headers.ContentLength > maxBytes)
                throw new ReleaseRejectedException($"{url.AbsolutePath} passa de {maxBytes} bytes");
            await using Stream body = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            byte[] chunk = new byte[81920];
            int read;
            while ((read = await body.ReadAsync(chunk, cancel).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > maxBytes) throw new ReleaseRejectedException($"{url.AbsolutePath} passa de {maxBytes} bytes");
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }

        public void Dispose() => _http.Dispose();

        /// <summary>Com <see cref="Refused"/>, a versão vai para a lista de recusadas e não é baixada de novo.</summary>
        sealed class ReleaseRejectedException : Exception
        {
            public ReleaseRejectedException(string message, Version? refused = null) : base(message) => Refused = refused;

            public Version? Refused { get; }
        }
    }
}
