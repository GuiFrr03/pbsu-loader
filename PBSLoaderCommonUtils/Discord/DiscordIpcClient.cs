using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PBSLoaderCommonUtils.Discord
{
    /// <summary>
    /// Cliente do pipe local do Discord (discord-ipc-0 a 9). Roda numa thread de trabalho: o jogo nunca espera o Discord,
    /// que pode estar fechado, abrir depois ou fechar no meio da partida (o cliente reconecta e reenvia a atividade).
    /// </summary>
    internal sealed class DiscordIpcClient : IDisposable
    {
        internal const string DefaultPipePrefix = "discord-ipc-";
        const int PipeCount = 10;

        readonly string _clientId;
        readonly string _pipePrefix;
        readonly TimeSpan _minSendInterval;
        readonly TimeSpan _retryDelay;
        readonly Action<string> _log;
        readonly object _lock = new();
        readonly SemaphoreSlim _wake = new(0);
        readonly SemaphoreSlim _writeGate = new(1, 1);
        readonly CancellationTokenSource _stop = new();
        string _current;
        bool _dirty;
        Task _loop;

        /// <summary>O Discord pediu para entrar numa sala (texto que a sala publicou em <see cref="SalaDiscord.SegredoDeEntrada"/>). Chega numa thread de trabalho.</summary>
        internal event Action<string> JoinRequested;

        internal bool Connected { get; private set; }

        // O Discord aceita 5 atualizações a cada 20 s.
        internal DiscordIpcClient(string clientId, Action<string> log, string pipePrefix = DefaultPipePrefix,
            TimeSpan? minSendInterval = null, TimeSpan? retryDelay = null)
        {
            _clientId = clientId;
            _log = log ?? (_ => { });
            _pipePrefix = pipePrefix;
            _minSendInterval = minSendInterval ?? TimeSpan.FromSeconds(4.2);
            _retryDelay = retryDelay ?? TimeSpan.FromSeconds(15);
        }

        internal void Start()
        {
            if (_loop != null) return;
            _loop = Task.Run(() => RunAsync(_stop.Token));
        }

        /// <summary>Troca a atividade (JSON do campo "activity"); null apaga. Pedidos iguais ao último não geram envio.</summary>
        internal void SetActivity(string activityJson)
        {
            lock (_lock)
            {
                if (_current == activityJson && !_dirty) return;
                _current = activityJson;
                _dirty = true;
            }
            _wake.Release();
        }

        async Task RunAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using NamedPipeClientStream pipe = await ConnectAsync(token).ConfigureAwait(false);
                    if (pipe != null) await RunSessionAsync(pipe, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception e) { _log("sessão encerrada: " + e.Message); }
                Connected = false;
                try { await Task.Delay(_retryDelay, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }

        async Task<NamedPipeClientStream> ConnectAsync(CancellationToken token)
        {
            for (int i = 0; i < PipeCount; i++)
            {
                var pipe = new NamedPipeClientStream(".", _pipePrefix + i, PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(200);
                    await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
                    return pipe;
                }
                catch (Exception) when (!token.IsCancellationRequested) { pipe.Dispose(); }
            }
            return null;
        }

        async Task RunSessionAsync(NamedPipeClientStream pipe, CancellationToken token)
        {
            using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
            await WriteAsync(pipe, IpcOpcode.Handshake, "{\"v\":1,\"client_id\":" + JsonSerializer.Serialize(_clientId) + "}", session.Token).ConfigureAwait(false);
            await ExpectReadyAsync(pipe, session.Token).ConfigureAwait(false);
            await WriteAsync(pipe, IpcOpcode.Frame, Command("SUBSCRIBE", "{}", "ACTIVITY_JOIN"), session.Token).ConfigureAwait(false);
            Connected = true;
            _log("conectado ao Discord");
            // O Discord limpa a presença ao perder o pipe: só há o que reenviar se existe uma atividade.
            lock (_lock) _dirty = _current != null;

            Task reader = ReadLoopAsync(pipe, session.Token);
            try { await WriteLoopAsync(pipe, reader, session.Token).ConfigureAwait(false); }
            finally { session.Cancel(); }
            try { await reader.ConfigureAwait(false); } catch (Exception) { /* o motivo já foi registrado pelo leitor */ }
        }

        async Task ExpectReadyAsync(Stream pipe, CancellationToken token)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var (ok, _, json) = await IpcFrame.ReadAsync(pipe, timeout.Token).ConfigureAwait(false);
            if (!ok) throw new EndOfStreamException("o Discord fechou o pipe no handshake");
            using JsonDocument doc = JsonDocument.Parse(json);
            string evt = doc.RootElement.TryGetProperty("evt", out JsonElement e) ? e.GetString() : null;
            if (evt != "READY") throw new InvalidDataException("handshake recusado pelo Discord: " + json);
        }

        async Task WriteLoopAsync(Stream pipe, Task reader, CancellationToken token)
        {
            DateTime lastSent = DateTime.MinValue;
            while (!token.IsCancellationRequested)
            {
                if (TryTakePending(out string json))
                {
                    TimeSpan remaining = _minSendInterval - (DateTime.UtcNow - lastSent);
                    if (remaining > TimeSpan.Zero && await Task.WhenAny(reader, Task.Delay(remaining, token)).ConfigureAwait(false) == reader) return;
                    // Durante a espera pode ter chegado coisa mais nova: manda sempre a última.
                    lock (_lock) { json = _current; _dirty = false; }
                    await SendActivityAsync(pipe, json, token).ConfigureAwait(false);
                    lastSent = DateTime.UtcNow;
                    continue;
                }
                if (await Task.WhenAny(_wake.WaitAsync(token), reader).ConfigureAwait(false) == reader) return;
            }
        }

        bool TryTakePending(out string json)
        {
            lock (_lock)
            {
                json = _current;
                return _dirty;
            }
        }

        async Task SendActivityAsync(Stream pipe, string activityJson, CancellationToken token)
        {
            string args = "{\"pid\":" + Environment.ProcessId + ",\"activity\":" + (activityJson ?? "null") + "}";
            try { await WriteAsync(pipe, IpcOpcode.Frame, Command("SET_ACTIVITY", args, null), token).ConfigureAwait(false); }
            catch (Exception)
            {
                lock (_lock) _dirty = true;
                throw;
            }
        }

        static string Command(string cmd, string argsJson, string evt)
        {
            var sb = new StringBuilder("{\"cmd\":\"").Append(cmd).Append("\",\"args\":").Append(argsJson);
            if (evt != null) sb.Append(",\"evt\":\"").Append(evt).Append('"');
            return sb.Append(",\"nonce\":\"").Append(Guid.NewGuid().ToString("N")).Append("\"}").ToString();
        }

        async Task WriteAsync(Stream pipe, IpcOpcode opcode, string json, CancellationToken token)
        {
            byte[] frame = IpcFrame.Encode(opcode, json);
            await _writeGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await pipe.WriteAsync(frame, 0, frame.Length, token).ConfigureAwait(false);
                await pipe.FlushAsync(token).ConfigureAwait(false);
            }
            finally { _writeGate.Release(); }
        }

        async Task ReadLoopAsync(Stream pipe, CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var (ok, opcode, json) = await IpcFrame.ReadAsync(pipe, token).ConfigureAwait(false);
                    if (!ok || opcode == IpcOpcode.Close) return;
                    if (opcode == IpcOpcode.Ping) await WriteAsync(pipe, IpcOpcode.Pong, json, token).ConfigureAwait(false);
                    else if (opcode == IpcOpcode.Frame) HandleFrame(json);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { _log("leitura encerrada: " + e.Message); }
        }

        void HandleFrame(string json)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(json);
                JsonElement root = doc.RootElement;
                string evt = root.TryGetProperty("evt", out JsonElement e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
                if (evt == "ACTIVITY_JOIN") RaiseJoin(root);
                else if (evt == "ERROR") _log("recusado pelo Discord: " + json);
            }
            catch (JsonException) { _log("resposta ilegível do Discord"); }
        }

        void RaiseJoin(JsonElement root)
        {
            if (!root.TryGetProperty("data", out JsonElement data) || !data.TryGetProperty("secret", out JsonElement secret)) return;
            string value = secret.ValueKind == JsonValueKind.String ? secret.GetString() : null;
            if (!string.IsNullOrEmpty(value)) JoinRequested?.Invoke(value);
        }

        public void Dispose()
        {
            _stop.Cancel();
            try { _loop?.Wait(TimeSpan.FromSeconds(1)); } catch (Exception) { /* encerrando */ }
        }
    }
}
