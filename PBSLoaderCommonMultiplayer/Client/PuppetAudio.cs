using System;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using PBSLoaderCommonUtils.Partida;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Clipes de áudio procedurais compartilhados por todos os fantoches (motor diesel de ônibus em loop contínuo,
    /// chiado pneumático de porta, descarga de freio de estacionamento e bip de ré), destruídos no fim da sessão.
    /// </summary>
    internal sealed class PuppetAudioLibrary : IDisposable
    {
        const int SampleRate = 22050;

        AudioClip? _engine;
        AudioClip? _doorAir;
        AudioClip? _brakeAir;
        AudioClip? _reverseBeep;
        bool _disposed;

        internal float VolumeScale { get; set; } = 0.75f;

        internal AudioClip? Engine => _disposed ? null : _engine ??= BuildEngineLoop();
        internal AudioClip? DoorAir => _disposed ? null : _doorAir ??= BuildAirHiss("MP_PortaAr", 0.72f, 0.08f, 0.22f, 0.35f);
        internal AudioClip? BrakeAir => _disposed ? null : _brakeAir ??= BuildAirHiss("MP_FreioAr", 0.52f, 0.02f, 0.14f, 0.55f);
        internal AudioClip? ReverseBeep => _disposed ? null : _reverseBeep ??= BuildReverseBeep();

        static AudioClip BuildEngineLoop()
        {
            // 2,0 s exatos de um ciclo diesel de 6 cilindros (frequência base de marcha lenta ~32 Hz, múltiplo inteiro em 2 s).
            int samples = SampleRate * 2;
            var data = new float[samples];
            var rng = new System.Random(4201);
            float lp = 0f;
            const float f0 = 32f;
            for (int i = 0; i < samples; i++)
            {
                float t = i / (float)SampleRate;
                float twoPi = MathF.PI * 2f * t;
                // Pulsação diesel (fundamental + harmônicos quentes + leve modulação de combustão).
                float pulse = 0.85f + 0.15f * MathF.Sin(twoPi * 16f);
                float tone = 0.42f * MathF.Sin(twoPi * f0)
                    + 0.28f * MathF.Sin(twoPi * f0 * 2f + 0.4f)
                    + 0.16f * MathF.Sin(twoPi * f0 * 3f + 1.1f)
                    + 0.09f * MathF.Sin(twoPi * f0 * 4f)
                    + 0.05f * MathF.Sin(twoPi * f0 * 6f);
                float white = (float)(rng.NextDouble() * 2.0 - 1.0);
                lp += (white - lp) * 0.06f;
                data[i] = Math.Clamp((tone * pulse + lp * 0.35f) * 0.55f, -0.95f, 0.95f);
            }
            return CreateClip("MP_MotorDiesel", data);
        }

        static AudioClip BuildAirHiss(string name, float durationSeconds, float attack, float decayStart, float cutoff)
        {
            int samples = (int)(SampleRate * durationSeconds);
            var data = new float[samples];
            var rng = new System.Random(name.GetHashCode());
            float lp = 0f;
            float prev = 0f;
            for (int i = 0; i < samples; i++)
            {
                float t = i / (float)SampleRate;
                float env = t < attack
                    ? t / Math.Max(0.001f, attack)
                    : t < decayStart
                        ? 1f
                        : MathF.Exp(-(t - decayStart) / Math.Max(0.05f, (durationSeconds - decayStart) * 0.42f));
                float white = (float)(rng.NextDouble() * 2.0 - 1.0);
                lp += (white - lp) * cutoff;
                float band = lp - prev * 0.65f;
                prev = lp;
                data[i] = Math.Clamp(band * env * 0.65f, -0.95f, 0.95f);
            }
            return CreateClip(name, data);
        }

        static AudioClip BuildReverseBeep()
        {
            int samples = (int)(SampleRate * 0.26f);
            var data = new float[samples];
            for (int i = 0; i < samples; i++)
            {
                float t = i / (float)SampleRate;
                float fadeIn = Math.Min(1f, t / 0.01f);
                float fadeOut = Math.Min(1f, (0.26f - t) / 0.015f);
                float env = Math.Max(0f, Math.Min(fadeIn, fadeOut));
                float wave = 0.75f * MathF.Sin(2f * MathF.PI * 1080f * t)
                    + 0.25f * MathF.Sin(2f * MathF.PI * 2160f * t);
                data[i] = wave * env * 0.35f;
            }
            return CreateClip("MP_BipRe", data);
        }

        static AudioClip CreateClip(string name, float[] samples)
        {
            AudioClip clip = AudioClip.Create(name, samples.Length, 1, SampleRate, false);
            clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
            clip.SetData((Il2CppStructArray<float>)samples, 0);
            return clip;
        }

        public void Dispose()
        {
            _disposed = true;
            Destroy(ref _engine);
            Destroy(ref _doorAir);
            Destroy(ref _brakeAir);
            Destroy(ref _reverseBeep);
        }

        static void Destroy(ref AudioClip? clip)
        {
            if (clip != null && !clip.WasCollected) UnityEngine.Object.Destroy(clip);
            clip = null;
        }
    }

    /// <summary>
    /// Fontes de som 3D espacializadas de um fantoche remoto: motor proporcional à velocidade/marcha virtual, chiado
    /// pneumático ao abrir/fechar portas ou mexer no freio de estacionamento, e bip de ré.
    /// </summary>
    internal sealed class PuppetAudio : IDisposable
    {
        const float MaxAudibleMetres = 68f;
        const float ReverseBeepIntervalSeconds = 0.8f;

        readonly PuppetAudioLibrary _library;
        readonly Transform _engineHost;
        readonly Transform _effectsHost;
        AudioSource? _engineSource;
        AudioSource? _fxSource;
        bool _hasPrevState;
        byte _prevDoorsMask;
        bool _prevParkingBrake;
        float _smoothedPitch = 0.82f;
        float _smoothedVolume;
        float _nextReverseBeep;

        internal PuppetAudio(PuppetAudioLibrary library, Transform engineHost, Transform effectsHost)
        {
            _library = library;
            _engineHost = engineHost;
            _effectsHost = effectsHost;
        }

        internal void Update(InterpolatedState state, DisplayLod display, float? distance, float timeSeconds, float deltaSeconds)
        {
            float master = Math.Clamp(_library.VolumeScale, 0f, 1f);
            bool audible = master > 0.005f
                && display != DisplayLod.Hidden
                && (distance == null || distance.Value <= MaxAudibleMetres)
                && !Sessao.Pausado;

            if (!audible)
            {
                if (_engineSource != null && !_engineSource.WasCollected && _engineSource.isPlaying) _engineSource.Pause();
                _hasPrevState = true;
                _prevDoorsMask = state.DoorsOpenMask;
                _prevParkingBrake = (state.Extras & VehicleExtras.ParkingBrake) != 0;
                return;
            }

            EnsureSources();
            float cabinFactor = Vista.Interna ? 0.55f : 1f;
            float volScale = master * cabinFactor;

            // Motor diesel: simula trocas de marcha automática conforme a velocidade para o ronco subir e cair de giro.
            bool engineOn = (state.Extras & VehicleExtras.EngineOn) != 0;
            if (_engineSource != null && !_engineSource.WasCollected)
            {
                if (engineOn)
                {
                    float speedMs = state.Sections.Count > 0 ? state.Sections[0].Velocity.Length() : 0f;
                    float speedKmh = speedMs * 3.6f;
                    float rpmRatio = VirtualRpmRatio(speedKmh);
                    float targetPitch = 0.78f + rpmRatio * 0.92f;
                    float targetVol = (0.28f + rpmRatio * 0.36f) * volScale;
                    float lerp = Math.Min(1f, Math.Max(0.01f, deltaSeconds) * 8f);
                    _smoothedPitch = Mathf.Lerp(_smoothedPitch, targetPitch, lerp);
                    _smoothedVolume = Mathf.Lerp(_smoothedVolume, targetVol, lerp);
                    _engineSource.pitch = _smoothedPitch;
                    _engineSource.volume = _smoothedVolume;
                    if (!_engineSource.isPlaying) _engineSource.Play();
                }
                else
                {
                    _smoothedVolume = Mathf.Lerp(_smoothedVolume, 0f, Math.Min(1f, Math.Max(0.01f, deltaSeconds) * 10f));
                    _engineSource.volume = _smoothedVolume;
                    if (_smoothedVolume < 0.01f && _engineSource.isPlaying) _engineSource.Stop();
                }
            }

            if (_fxSource != null && !_fxSource.WasCollected)
            {
                bool parking = (state.Extras & VehicleExtras.ParkingBrake) != 0;
                if (_hasPrevState)
                {
                    if (state.DoorsOpenMask != _prevDoorsMask && _library.DoorAir is { } doorClip)
                        _fxSource.PlayOneShot(doorClip, 0.55f * volScale);
                    if (parking != _prevParkingBrake && _library.BrakeAir is { } brakeClip)
                        _fxSource.PlayOneShot(brakeClip, 0.50f * volScale);
                }
                _prevDoorsMask = state.DoorsOpenMask;
                _prevParkingBrake = parking;
                _hasPrevState = true;

                if ((state.Lights & LightFlags.Reverse) != 0 && timeSeconds >= _nextReverseBeep && _library.ReverseBeep is { } beep)
                {
                    _fxSource.PlayOneShot(beep, 0.40f * volScale);
                    _nextReverseBeep = timeSeconds + ReverseBeepIntervalSeconds;
                }
            }
        }

        // Converte velocidade (km/h) em faixa normalizada de giro [0..1] com trocas suaves de 5 marchas.
        internal static float VirtualRpmRatio(float speedKmh)
        {
            if (speedKmh < 1f) return 0f;
            if (speedKmh < 18f) return Math.Clamp(speedKmh / 18f, 0f, 1f);
            if (speedKmh < 34f) return 0.32f + ((speedKmh - 18f) / 16f) * 0.65f;
            if (speedKmh < 52f) return 0.36f + ((speedKmh - 34f) / 18f) * 0.60f;
            if (speedKmh < 72f) return 0.40f + ((speedKmh - 52f) / 20f) * 0.55f;
            return Math.Clamp(0.45f + ((speedKmh - 72f) / 35f) * 0.55f, 0f, 1f);
        }

        void EnsureSources()
        {
            if (_engineSource == null && _engineHost != null && !_engineHost.WasCollected && _library.Engine is { } clip)
            {
                _engineSource = Configure3D(_engineHost.gameObject.AddComponent<AudioSource>());
                _engineSource.clip = clip;
                _engineSource.loop = true;
                _engineSource.playOnAwake = false;
                _engineSource.volume = 0f;
            }
            if (_fxSource == null && _effectsHost != null && !_effectsHost.WasCollected)
            {
                _fxSource = Configure3D(_effectsHost.gameObject.AddComponent<AudioSource>());
                _fxSource.loop = false;
                _fxSource.playOnAwake = false;
            }
        }

        static AudioSource Configure3D(AudioSource source)
        {
            source.spatialBlend = 1f;
            source.rolloffMode = AudioRolloffMode.Logarithmic;
            source.minDistance = 4.5f;
            source.maxDistance = 65f;
            source.dopplerLevel = 0.35f;
            return source;
        }

        public void Dispose()
        {
            if (_engineSource != null && !_engineSource.WasCollected)
            {
                _engineSource.Stop();
                UnityEngine.Object.Destroy(_engineSource);
            }
            if (_fxSource != null && !_fxSource.WasCollected)
            {
                _fxSource.Stop();
                UnityEngine.Object.Destroy(_fxSource);
            }
            _engineSource = null;
            _fxSource = null;
        }
    }
}
