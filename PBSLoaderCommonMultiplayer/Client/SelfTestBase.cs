using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using MelonLoader;
using MelonLoader.Utils;
using PBSLoaderCommonMultiplayer.Protocol.Servers;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Roteiro de autoteste no jogo: um passo por vez, cada um esperando uma condição com prazo, com capturas de tela e um
    /// relatório em <c>UserData/PBSLoaderCommonMultiplayer</c>. No fim, fecha o jogo.
    /// </summary>
    internal abstract class SelfTestBase
    {
        const double StartAfterSeconds = 12;
        const double ScreenSettleSeconds = 1.5;

        readonly string _reportFile;
        readonly List<string> _report = new();
        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly Stopwatch _stepClock = new();
        int _failures;
        Action? _pending;
        int _pendingFrame;

        protected SelfTestBase(MultiplayerFlow flow, string address, string reportFile, string capturePrefix)
        {
            Flow = flow;
            Address = address;
            _reportFile = reportFile;
            Folder = Path.Combine(MelonEnvironment.UserDataDirectory, PBSLoaderCommonMultiplayerMod.ModName);
            Directory.CreateDirectory(Folder);
            foreach (string old in Directory.GetFiles(Folder, capturePrefix + "*.png")) File.Delete(old);
        }

        protected MultiplayerFlow Flow { get; }

        protected string Address { get; }

        protected string Folder { get; }

        protected int Step { get; private set; }

        protected double StepSeconds => _stepClock.Elapsed.TotalSeconds;

        protected bool Settled() => StepSeconds > ScreenSettleSeconds;

        internal void Tick()
        {
            if (Step == 0 && _clock.Elapsed.TotalSeconds < StartAfterSeconds) return;
            if (!_stepClock.IsRunning) _stepClock.Start();
            if (_pending != null)
            {
                if (Time.frameCount < _pendingFrame) return;
                Action then = _pending;
                _pending = null;
                then();
                return;
            }
            RunStep(Step);
        }

        protected abstract void RunStep(int step);

        protected void Note(string line) => _report.Add(line);

        protected bool Check(bool ok, string what)
        {
            if (!ok) _failures++;
            _report.Add((ok ? "ok     " : "FALHOU ") + what);
            return ok;
        }

        protected void Next()
        {
            Step++;
            _stepClock.Restart();
        }

        protected void WaitFor(Func<bool> done, double seconds, string what, Action then, string? capture)
        {
            if (done())
            {
                Check(true, what);
                if (capture == null)
                {
                    then();
                    return;
                }
                ScreenCapture.CaptureScreenshot(Path.Combine(Folder, capture + ".png"));
                _pending = then;
                _pendingFrame = Time.frameCount + 2;
                return;
            }
            if (StepSeconds < seconds) return;
            Check(false, what + " (prazo esgotado)");
            Finish();
        }

        protected void AddServer()
        {
            Flow.Servers.Open();
            Flow.Servers.NewAddress = Address;
            string? error = Flow.Servers.AddTypedAddress();
            if (error != null && ServerAddress.TryParse(Address, out ServerAddress? typed, out _))
                Flow.Servers.Selected = Flow.Servers.Servers.Entries.FirstOrDefault(e => e.Address.Equals(typed));
            Check(Flow.Servers.Selected != null, "endereço adicionado ou já presente" + (error != null ? $" ({error})" : ""));
            Check(Flow.Servers.Screen.Aberta, "tela de servidores aberta");
            Next();
        }

        protected void OpenContent()
        {
            Check(Flow.Servers.Blocker() == null, "servidor pode avançar: " + (Flow.Servers.Blocker() ?? "ok"));
            ServerEntry server = Flow.Servers.Selected!;
            Note($"info: {server.Info!.ServerName}, mapa {server.Info.MapName}, {server.PingMs} ms");
            Flow.Servers.Screen.Fechar();
            Flow.OpenContent(server);
            Check(Flow.Content.Vehicles.Aberta, "tela de veículo aberta");
            Next();
        }

        protected ItemState? MapState() =>
            Flow.Session?.Catalog == null ? null : Flow.Session.State(Flow.Session.Catalog.Map.ManifestSha256);

        protected virtual void BeforeQuit()
        {
        }

        protected void Finish()
        {
            if (Step == int.MaxValue) return;
            Step = int.MaxValue;
            BeforeQuit();
            _report.Add(_failures == 0 ? "RESULTADO: tudo certo" : $"RESULTADO: {_failures} falha(s)");
            File.WriteAllLines(Path.Combine(Folder, _reportFile), _report);
            MelonLogger.Msg($"[Multiplayer] {_reportFile}: " + _report.Last());
            Application.Quit();
        }
    }
}
