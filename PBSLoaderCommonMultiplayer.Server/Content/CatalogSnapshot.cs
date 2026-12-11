using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using PBSLoaderCommonMultiplayer.Protocol.Content;

namespace PBSLoaderCommonMultiplayer.Server.Content
{
    internal sealed record CatalogVersion(byte[] Bytes, byte[] Digest);

    /// <summary>
    /// O catálogo que o servidor serve, em memória, com o hash que a sessão anuncia: o HTTP e o handshake leem a mesma cópia
    /// (<see cref="Latest"/>). O arquivo é conferido no máximo uma vez por <see cref="RecheckMs"/>; um <c>preparar</c> rodando
    /// com o servidor no ar troca a cópia sem reiniciar, e o cliente que recebeu o hash antigo vê a divergência e pede de novo.
    /// </summary>
    internal sealed class CatalogSnapshot
    {
        internal const long RecheckMs = 1000;

        readonly string _path;
        readonly Func<long> _nowMs;
        readonly object _gate = new();
        CatalogVersion? _current;
        DateTime _writeUtc;
        long _length = -1;
        long _checkedAtMs;
        bool _checkedOnce;

        public CatalogSnapshot(string preparedFolder, Func<long>? nowMs = null)
        {
            _path = Path.Combine(preparedFolder, CatalogJson.FileName);
            _nowMs = nowMs ?? (() => Environment.TickCount64);
        }

        /// <summary>A cópia atual, ou null se não há catálogo (ou ele passa de <see cref="CatalogJson.MaxBytes"/>).</summary>
        public CatalogVersion? Current
        {
            get
            {
                lock (_gate)
                {
                    long now = _nowMs();
                    if (!_checkedOnce || now - _checkedAtMs >= RecheckMs)
                    {
                        _checkedOnce = true;
                        _checkedAtMs = now;
                        Refresh();
                    }
                    return _current;
                }
            }
        }

        /// <summary>A última cópia lida, sem ir ao disco; para a thread da rede, enquanto outra rotina chama <see cref="Current"/>.</summary>
        public CatalogVersion? Latest => Volatile.Read(ref _current);

        void Refresh()
        {
            try
            {
                var info = new FileInfo(_path);
                if (!info.Exists)
                {
                    _current = null;
                    _length = -1;
                    return;
                }
                if (_current != null && info.LastWriteTimeUtc == _writeUtc && info.Length == _length) return;
                if (info.Length > CatalogJson.MaxBytes)
                {
                    _current = null;
                    return;
                }
                byte[] bytes;
                using (var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (stream.Length > CatalogJson.MaxBytes) return;
                    bytes = new byte[stream.Length];
                    stream.ReadExactly(bytes);
                }
                _current = new CatalogVersion(bytes, SHA256.HashData(bytes));
                _writeUtc = info.LastWriteTimeUtc;
                _length = info.Length;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // O preparar pode estar trocando o arquivo agora: fica a cópia anterior até a próxima conferência.
            }
        }
    }
}
