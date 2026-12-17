using System;
using System.Collections.Generic;
using Il2Cpp;
using PBSLoaderCommonUtils.Entrada;
using PBSLoaderCommonUtils.Partida;
using PBSLoaderCommonUtils.Veiculos;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// O jogador sentado no ônibus de outro: a câmera do jogo fica no banco (olhar pelo mouse) e o próprio ônibus fica
    /// parado onde estava, sem teclado do jogo. A câmera não muda de pai; só deixa de ser movida pelo jogo
    /// (<see cref="Vista.Assumir"/>), então o modo a pé pode assumir dela sem perder o lugar de volta.
    /// </summary>
    internal sealed class RiderView
    {
        const string Owner = "PBSLoaderCommonMultiplayer.Carona";
        /// <summary>Altura dos olhos acima do marcador do banco, que fica na altura do quadril de quem senta.</summary>
        internal const float SeatedEyeHeight = 0.75f;
        internal const float EyeForward = 0.08f;
        const float YawLimit = 150f;
        const float PitchLimit = 80f;
        const float NearClip = 0.05f;
        const float TiltFollowPerSecond = 10f;
        const float DefaultSensitivity = 2f;

        readonly List<(Rigidbody Body, RigidbodyConstraints Before)> _frozen = new();
        Camera? _camera;
        float _nearBefore;
        float _yaw, _pitch;
        Quaternion _tilt;
        bool _hasTilt, _pausedBefore;

        internal bool Active { get; private set; }

        internal Vector3 LastEye { get; private set; }

        internal int FrozenBodies => _frozen.Count;

        internal void Begin()
        {
            if (Active) return;
            Active = true;
            _yaw = _pitch = 0f;
            _hasTilt = false;
            _pausedBefore = true;
            FreezeOwnBus();
            _camera = MouseOrbitCSHARP.instance?.GetComponent<Camera>() ?? Camera.main;
            if (_camera != null)
            {
                _nearBefore = _camera.nearClipPlane;
                _camera.nearClipPlane = Math.Min(_nearBefore, NearClip);
            }
        }

        /// <summary>No Update: teclado e cursor ficam com a carona e o mouse gira a cabeça.</summary>
        internal void Tick()
        {
            if (!Active) return;
            Vista.Assumir(Owner);
            bool paused = MepMobileControls.taPausado;
            if (!paused)
            {
                // Com o teclado do jogo suspenso, o Esc não chega ao jogo: a pausa sai daqui, como no modo a pé.
                Teclado.SuspenderJogo(Owner);
                Mouse.Prender(Owner);
                if (!_pausedBefore && Input.GetKeyDown(KeyCode.Escape)) MepMobileControls.instance?.ClicouPausaDespausa(false);
            }
            _pausedBefore = paused;
            if (paused || Mouse.Solto) return;
            float sensitivity = Sensitivity();
            _yaw = Mathf.Clamp(_yaw + Input.GetAxisRaw("Mouse X") * sensitivity, -YawLimit, YawLimit);
            _pitch = Mathf.Clamp(_pitch - Input.GetAxisRaw("Mouse Y") * sensitivity, -PitchLimit, PitchLimit);
        }

        /// <summary>No LateUpdate, depois que o fantoche andou neste quadro.</summary>
        internal void Place(Vector3 seatPosition, Quaternion seatRotation, float deltaSeconds)
        {
            if (!Active) return;
            Vista.Assumir(Owner);
            Transform? camera = MouseOrbitCSHARP.instance?.transform;
            if (camera == null) return;
            _tilt = _hasTilt ? Quaternion.Slerp(_tilt, seatRotation, 1f - Mathf.Exp(-TiltFollowPerSecond * deltaSeconds)) : seatRotation;
            _hasTilt = true;
            LastEye = seatPosition + seatRotation * new Vector3(0f, SeatedEyeHeight, EyeForward);
            camera.SetPositionAndRotation(LastEye, _tilt * Quaternion.Euler(_pitch, _yaw, 0f));
            MouseOrbitCSHARP.tahNaCameraInterna = true;
        }

        /// <param name="returnToDriverSeat">Falso quando o modo a pé já assumiu a câmera.</param>
        internal void End(bool returnToDriverSeat)
        {
            if (!Active) return;
            Active = false;
            Unfreeze();
            if (_camera != null && !_camera.WasCollected) _camera.nearClipPlane = _nearBefore;
            _camera = null;
            Teclado.SuspenderJogo(Owner, false);
            Mouse.Prender(Owner, false);
            Vista.Assumir(Owner, false);
            if (returnToDriverSeat) MepMobileControls.instance?.SetCameraMotorista();
        }

        void FreezeOwnBus()
        {
            Transform? root = Veiculo.Raiz;
            if (root == null || root.WasCollected) return;
            foreach (Rigidbody body in root.GetComponentsInChildren<Rigidbody>(false))
            {
                if (body == null || body.WasCollected || body.isKinematic) continue;
                _frozen.Add((body, body.constraints));
                body.velocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
                body.constraints = RigidbodyConstraints.FreezeAll;
            }
        }

        void Unfreeze()
        {
            foreach ((Rigidbody body, RigidbodyConstraints before) in _frozen)
                if (body != null && !body.WasCollected) body.constraints = before;
            _frozen.Clear();
        }

        static float Sensitivity()
        {
            float configured = MelonLoader.MelonPreferences.GetEntry<float>(AndarAPe.Categoria, "Sensibilidade")?.Value ?? DefaultSensitivity;
            return configured > 0f ? configured : DefaultSensitivity;
        }
    }
}
