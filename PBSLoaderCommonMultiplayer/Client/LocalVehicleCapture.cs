using System;
using System.Collections.Generic;
using PBSLoaderCommonMultiplayer.Export;
using PBSLoaderCommonMultiplayer.Protocol;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonUtils.Veiculos;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Lê o ônibus do jogador para o snapshot: as seções na mesma ordem da exportação (<see cref="PuppetRig.FindSections"/>),
    /// em coordenadas de mapa, e os sinais do <see cref="Veiculo"/>.
    /// </summary>
    internal sealed class LocalVehicleCapture
    {
        // As juntas dos articulados podem aparecer alguns quadros depois do ônibus; as seções só valem depois de quatro
        // leituras iguais, uma a cada 250 ms.
        const int StableReads = 4;
        const long ReadIntervalMs = 250;

        readonly MapAnchor _anchor;
        readonly List<Transform> _sections = new();
        readonly List<Rigidbody?> _bodies = new();
        readonly List<Vector3> _lastPositions = new();
        long _lastReadMs;
        long _nextScanMs;
        int _generation = -1;
        int _scannedCount;
        int _equalScans;

        internal LocalVehicleCapture(MapAnchor anchor) => _anchor = anchor;

        /// <summary>
        /// Seções do ônibus atual, ou 0 sem ônibus ou enquanto o número ainda pode mudar. Relê quando o jogo troca de veículo.
        /// </summary>
        internal int Sections(long nowMs)
        {
            Refresh(nowMs);
            return _sections.Count;
        }

        /// <summary>Seções já estáveis, na ordem do snapshot; vazia antes de <see cref="Sections"/> estabilizar.</summary>
        internal IReadOnlyList<Transform> SectionTransforms => _sections;

        /// <summary>Geração do <see cref="Veiculo"/> que as seções descrevem.</summary>
        internal int Generation => _generation;

        /// <summary>Posição atual da primeira seção em coordenadas de mapa, ou null se ainda não estabilizou.</summary>
        internal System.Numerics.Vector3? CurrentMapPosition()
        {
            if (_sections.Count == 0) return null;
            Transform root = _sections[0];
            if (root == null || root.WasCollected) return null;
            return ToNumerics(_anchor.ToMap(root.position));
        }

        /// <summary>Limpa referências ao veículo atual (ex.: antes de trocar de ônibus na mesma sessão).</summary>
        internal void Reset() => Reset(-1);

        void Refresh(long nowMs)
        {
            if (!Veiculo.Existe || Veiculo.Raiz == null)
            {
                Reset(-1);
                return;
            }
            if (_generation != Veiculo.Geracao) Reset(Veiculo.Geracao);
            if (_sections.Count > 0 || nowMs < _nextScanMs) return;
            _nextScanMs = nowMs + ReadIntervalMs;
            List<Transform> found = PuppetRig.FindSections(Veiculo.Raiz.gameObject);
            int count = Math.Min(found.Count, ProtocolLimits.MaxSections);
            _equalScans = count == _scannedCount ? _equalScans + 1 : 1;
            _scannedCount = count;
            if (_equalScans < StableReads) return;
            for (int i = 0; i < count; i++)
            {
                _sections.Add(found[i]);
                _bodies.Add(found[i].GetComponent<Rigidbody>());
                _lastPositions.Add(_anchor.ToMap(found[i].position));
            }
            _lastReadMs = 0;
        }

        void Reset(int generation)
        {
            _sections.Clear();
            _bodies.Clear();
            _lastPositions.Clear();
            _generation = generation;
            _scannedCount = 0;
            _equalScans = 0;
            _nextScanMs = 0;
        }

        /// <summary>Estado atual, ou null sem ônibus ou com seção destruída.</summary>
        internal LocalVehicleState? Read(long nowMs)
        {
            Refresh(nowMs);
            if (_sections.Count == 0) return null;
            var poses = new SectionPose[_sections.Count];
            for (int i = 0; i < poses.Length; i++)
            {
                Transform section = _sections[i];
                if (section == null || section.WasCollected) return null;
                Vector3 position = _anchor.ToMap(section.position);
                Vector3 velocity = Velocity(i, position, nowMs);
                _lastPositions[i] = position;
                poses[i] = new SectionPose(ToNumerics(position), ToNumerics(section.rotation), ToNumerics(velocity));
            }
            _lastReadMs = nowMs;
            return VehicleSignals.Compose(Signals(), poses);
        }

        // Seção sem Rigidbody próprio: a velocidade sai da diferença entre duas leituras, em coordenadas de mapa.
        // Limita a magnitude abaixo de ProtocolLimits.MaxSpeed para picos de física ou origem flutuante nunca causarem Flooding.
        Vector3 Velocity(int section, Vector3 position, long nowMs)
        {
            Rigidbody? body = _bodies[section];
            Vector3 velocity;
            if (body != null && !body.WasCollected)
            {
                velocity = body.velocity;
            }
            else
            {
                long elapsedMs = nowMs - _lastReadMs;
                velocity = _lastReadMs == 0 || elapsedMs <= 0
                    ? Vector3.zero
                    : (position - _lastPositions[section]) / (elapsedMs / 1000f);
            }
            float mag = velocity.magnitude;
            if (!float.IsFinite(mag)) return Vector3.zero;
            const float maxSafeSpeed = ProtocolLimits.MaxSpeed - 5f;
            return mag > maxSafeSpeed ? velocity * (maxSafeSpeed / mag) : velocity;
        }

        static GameSignals Signals()
        {
            var doors = new List<bool>();
            foreach (Porta door in Veiculo.Portas.Todas) doors.Add(door.Aberta);
            return new GameSignals(
                Veiculo.Luzes.Farol switch { Farol.Baixo => HeadlightMode.Low, Farol.Alto => HeadlightMode.High, _ => HeadlightMode.Off },
                Veiculo.Luzes.Seta switch
                {
                    Seta.Esquerda => BlinkerMode.Left,
                    Seta.Direita => BlinkerMode.Right,
                    Seta.Alerta => BlinkerMode.Hazard,
                    _ => BlinkerMode.None,
                },
                Veiculo.Luzes.PiscaAceso,
                Veiculo.Luzes.Re,
                Veiculo.Luzes.Freio,
                Veiculo.Luzes.Internas,
                Veiculo.Cabine.ParadaSolicitada,
                Veiculo.EletricaLigada,
                Veiculo.Pedais.FreioDeMaoPuxado,
                Veiculo.Cabine.Limpadores > 0,
                Veiculo.Motor.Ligado,
                doors,
                Veiculo.Cabine.PassageirosABordo,
                Veiculo.Pedais.Direcao,
                Veiculo.Cabine.Buzinando);
        }

        internal static System.Numerics.Vector3 ToNumerics(Vector3 v) => new(v.x, v.y, v.z);

        internal static System.Numerics.Quaternion ToNumerics(Quaternion q) => new(q.x, q.y, q.z, q.w);

        internal static Vector3 ToUnity(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

        internal static Quaternion ToUnity(System.Numerics.Quaternion q) => new(q.X, q.Y, q.Z, q.W);
    }
}
