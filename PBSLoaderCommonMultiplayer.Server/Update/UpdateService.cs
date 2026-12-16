using System;
using System.Threading;
using System.Threading.Tasks;
using PBSLoaderCommonMultiplayer.Server.Config;

namespace PBSLoaderCommonMultiplayer.Server.Update
{
    /// <summary>
    /// Procura versão nova de tempos em tempos e diz ao laço do servidor quando parar para trocar: só com versão pronta e
    /// o servidor sem conexões nem downloads há <see cref="UpdateConfig.IdleMinutes"/> minutos seguidos.
    /// </summary>
    internal sealed class UpdateService : IDisposable
    {
        static readonly TimeSpan DisposeWait = TimeSpan.FromSeconds(10);

        readonly UpdateConfig _config;
        readonly ReleaseChecker _checker;
        readonly Action<string> _info;
        readonly long _idleMs;
        readonly CancellationTokenSource _cancel = new();
        Timer? _timer;
        Task _inFlight = Task.CompletedTask;
        int _busy;
        Version? _ready;
        long _emptySinceMs = -1;

        public UpdateService(UpdateConfig config, ReleaseChecker checker, Action<string> info, long minuteMs = 60_000)
        {
            _config = config;
            _checker = checker;
            _info = info;
            _idleMs = config.IdleMinutes * minuteMs;
        }

        public Version? ReadyVersion => Volatile.Read(ref _ready);

        public void Start(TimeSpan firstCheck) =>
            _timer = new Timer(_ => CheckInBackground(), null, firstCheck, TimeSpan.FromHours(_config.CheckEveryHours));

        void CheckInBackground()
        {
            if (_cancel.IsCancellationRequested || Interlocked.Exchange(ref _busy, 1) != 0) return;
            Volatile.Write(ref _inFlight, CheckOnceAsync());
        }

        public async Task CheckOnceAsync()
        {
            try
            {
                Version? found = await _checker.CheckAsync(_cancel.Token).ConfigureAwait(false);
                if (found != null && found != ReadyVersion)
                {
                    Volatile.Write(ref _ready, found);
                    _info($"[Atualização] versão {ReleaseManifest.Format(found)} pronta; troca quando o servidor ficar {_config.IdleMinutes} min sem jogadores (ou na próxima subida).");
                }
            }
            finally
            {
                Interlocked.Exchange(ref _busy, 0);
            }
        }

        /// <summary>Chamado a cada volta do laço do servidor, na mesma thread.</summary>
        public bool ShouldRestart(int activeConnections, long nowMs)
        {
            if (activeConnections > 0)
            {
                _emptySinceMs = -1;
                return false;
            }
            if (_emptySinceMs < 0) _emptySinceMs = nowMs;
            return ReadyVersion != null && nowMs - _emptySinceMs >= _idleMs;
        }

        public void Dispose()
        {
            _cancel.Cancel();
            using (var timerStopped = new ManualResetEvent(false))
            {
                if (_timer != null && _timer.Dispose(timerStopped)) timerStopped.WaitOne(DisposeWait);
            }
            Task inFlight = Volatile.Read(ref _inFlight);
            try
            {
                inFlight.Wait(DisposeWait);
            }
            catch (AggregateException)
            {
                // A busca cancelada termina com exceção; o que importa é saber se ela já parou.
            }
            // Busca presa além da espera fica com o HttpClient vivo: o processo está saindo de qualquer jeito.
            if (!inFlight.IsCompleted) return;
            _checker.Dispose();
            _cancel.Dispose();
        }
    }
}
