using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using PBSLoaderCommonUtils.Midia;
using PBSLoaderCommonUtils.Partida;
using PBSLoaderCommonUtils.Veiculos;
using UnityEngine;
using UnityEngine.Audio;

namespace PBSLoaderCommonMultiplayer.Client
{
    internal sealed class VehicleSoundSet
    {
        internal AudioClip? EngineIdle;
        internal AudioClip? EngineRev;
        internal AudioClip? Horn;
        internal AudioClip? Door;
        internal AudioClip? Brake;
        internal bool UsesRealEngine;
        internal List<AudioClip> OwnedClips { get; } = new();
    }

    /// <summary>
    /// Carrega e compartilha os sons de cada modelo de ônibus usado pelos outros jogadores (lendo os arquivos reais de
    /// <c>sounds1</c> quando o mod está disponível no disco, ou caindo para clipes procedurais de motor diesel, buzina
    /// pneumática dupla, chiado de porta/freio e bip de ré). Destruído no fim da sessão.
    /// </summary>
    internal sealed class PuppetAudioLibrary : IDisposable
    {
        const int SampleRate = 22050;

        readonly ContentSession? _content;
        readonly Dictionary<string, VehicleSoundSet> _byVehicle = new(StringComparer.OrdinalIgnoreCase);
        AudioClip? _fallbackEngine;
        AudioClip? _fallbackHorn;
        AudioClip? _fallbackDoorAir;
        AudioClip? _fallbackBrakeAir;
        AudioClip? _reverseBeep;
        List<(AudioClip Idle, AudioClip? Moving)>? _trafficEngines;
        bool _disposed;

        internal PuppetAudioLibrary(ContentSession? content = null)
        {
            _content = content;
        }

        internal float VolumeScale { get; set; } = 0.85f;

        internal AudioClip? ReverseBeep => _disposed ? null : _reverseBeep ??= BuildReverseBeep();

        internal VehicleSoundSet For(string vehicleId)
        {
            if (_disposed) return new VehicleSoundSet();
            if (_byVehicle.TryGetValue(vehicleId, out VehicleSoundSet? existing)) return existing;

            var set = new VehicleSoundSet();
            BusSoundFiles? local = FindBusSounds(vehicleId);
            if (local != null)
            {
                set.EngineIdle = LoadOwned(set, local.EngineIdle);
                set.EngineRev = LoadOwned(set, local.EngineRev);
                set.Horn = LoadOwned(set, local.Horn);
                set.Door = LoadOwned(set, local.Door);
                set.Brake = LoadOwned(set, local.Brake);
                set.UsesRealEngine = set.EngineIdle != null;
            }

            if (set.EngineIdle == null && TrafficBusEngine(vehicleId) is { } traffic)
            {
                set.EngineIdle = traffic.Idle;
                set.EngineRev = traffic.Moving;
            }
            set.EngineIdle ??= _fallbackEngine ??= BuildEngineLoop();
            set.Horn ??= _fallbackHorn ??= BuildBusHornLoop();
            set.Door ??= _fallbackDoorAir ??= BuildAirHiss("MP_PortaAr", 0.72f, 0.08f, 0.22f, 0.35f);
            set.Brake ??= _fallbackBrakeAir ??= BuildAirHiss("MP_FreioAr", 0.52f, 0.02f, 0.14f, 0.55f);

            _byVehicle[vehicleId] = set;
            return set;
        }

        BusSoundFiles? FindBusSounds(string vehicleId)
        {
            if (string.IsNullOrWhiteSpace(vehicleId)) return null;
            CatalogVehicle? vehicle = _content?.Catalog?.Vehicles.FirstOrDefault(v => v.Id == vehicleId);
            if (_content != null && vehicle != null)
            {
                string installedRoot = _content.ItemRoot(ContentKind.Bus, vehicle.Folder);
                if (ClassicBusSounds.FindLocal(installedRoot, vehicleId) is { } fromInstalled) return fromInstalled;
            }
            return ClassicBusSounds.FindLocal(Caminhos.ModsDeOnibus, vehicleId);
        }

        // Os clipes são do jogo (prefabs do tráfego) e não entram em OwnedClips: destruí-los tiraria o som dos ônibus AI.
        internal int TrafficEngineCount => (_trafficEngines is { Count: > 0 } ? _trafficEngines : _trafficEngines = CollectTrafficBusEngines()).Count;

        (AudioClip Idle, AudioClip? Moving)? TrafficBusEngine(string vehicleId)
        {
            if (_trafficEngines == null || _trafficEngines.Count == 0) _trafficEngines = CollectTrafficBusEngines();
            int index = ClassicBusSounds.TrafficSoundIndex(vehicleId, _trafficEngines.Count);
            return index < 0 ? null : _trafficEngines[index];
        }

        static List<(AudioClip Idle, AudioClip? Moving)> CollectTrafficBusEngines()
        {
            var engines = new List<(AudioClip, AudioClip?)>();
            try
            {
                Il2Cpp.MEPAI_BusesSlots? slots = Il2Cpp.MEPAI_BusesSlots.instance;
                if (slots == null || slots.WasCollected || slots.prefabsBusesRight == null) return engines;
                foreach (GameObject prefab in slots.prefabsBusesRight)
                {
                    if (prefab == null || prefab.WasCollected) continue;
                    Il2Cpp.NovoAI_SegueWaypoint? ai = prefab.GetComponentInChildren<Il2Cpp.NovoAI_SegueWaypoint>(true);
                    AudioClip? idle = Alive(ai?.somParado) ?? Alive(ai?.componenteAudio?.clip) ?? FirstLoopingClip(prefab);
                    if (idle == null) continue;
                    engines.Add((idle, Alive(ai?.somAndando)));
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                MelonLoader.MelonLogger.Warning($"[Multiplayer] som dos ônibus do tráfego: {e.GetType().Name}: {e.Message}");
            }
            return engines;
        }

        static AudioClip? Alive(AudioClip? clip) => clip != null && !clip.WasCollected ? clip : null;

        static AudioClip? FirstLoopingClip(GameObject prefab)
        {
            foreach (AudioSource source in prefab.GetComponentsInChildren<AudioSource>(true))
                if (source != null && !source.WasCollected && source.loop && Alive(source.clip) is { } clip) return clip;
            return null;
        }

        internal static string DescribeTrafficBusAudio()
        {
            Il2Cpp.MEPAI_BusesSlots? slots = Il2Cpp.MEPAI_BusesSlots.instance;
            if (slots == null || slots.WasCollected || slots.prefabsBusesRight == null) return "sem MEPAI_BusesSlots";
            var parts = new List<string>();
            foreach (GameObject prefab in slots.prefabsBusesRight)
            {
                if (prefab == null || prefab.WasCollected) continue;
                Il2Cpp.NovoAI_SegueWaypoint? ai = prefab.GetComponentInChildren<Il2Cpp.NovoAI_SegueWaypoint>(true);
                var sources = new List<string>();
                foreach (AudioSource source in prefab.GetComponentsInChildren<AudioSource>(true))
                    sources.Add($"{source.name}:{Alive(source.clip)?.name ?? "-"}{(source.loop ? " (loop)" : "")}");
                parts.Add($"{prefab.name}: IA {(ai != null)}, parado {Alive(ai?.somParado)?.name ?? "-"}, andando {Alive(ai?.somAndando)?.name ?? "-"}, "
                    + $"aleatório {ai?.podeRandomizarAudio}, fontes [{string.Join(", ", sources)}]");
            }
            return string.Join(" | ", parts);
        }

        static AudioClip? LoadOwned(VehicleSoundSet set, string? path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            AudioClip? clip = Carregar.Som(path);
            if (clip != null) set.OwnedClips.Add(clip);
            return clip;
        }

        /// <summary>Libera os clipes carregados de disco de ônibus que não estão mais sendo usados por nenhum jogador remoto.</summary>
        internal void PruneUnused(HashSet<string> activeVehicleIds)
        {
            var stale = new List<string>();
            foreach (KeyValuePair<string, VehicleSoundSet> pair in _byVehicle)
            {
                if (activeVehicleIds.Contains(pair.Key)) continue;
                foreach (AudioClip clip in pair.Value.OwnedClips)
                    if (clip != null && !clip.WasCollected) UnityEngine.Object.Destroy(clip);
                pair.Value.OwnedClips.Clear();
                stale.Add(pair.Key);
            }
            foreach (string key in stale) _byVehicle.Remove(key);
        }

        static AudioClip BuildEngineLoop()
        {
            // 2,0 s de ciclo diesel audível em qualquer caixa/fone (fundamental 85 Hz + harmônicos ricos + combustão).
            int samples = SampleRate * 2;
            var data = new float[samples];
            var rng = new System.Random(4201);
            float lp = 0f;
            const float f0 = 85f;
            for (int i = 0; i < samples; i++)
            {
                float t = i / (float)SampleRate;
                float twoPi = MathF.PI * 2f * t;
                float pulse = 0.80f + 0.20f * MathF.Sin(twoPi * 22f);
                float tone = 0.38f * MathF.Sin(twoPi * f0)
                    + 0.30f * MathF.Sin(twoPi * f0 * 2f + 0.35f)
                    + 0.20f * MathF.Sin(twoPi * f0 * 3f + 1.0f)
                    + 0.14f * MathF.Sin(twoPi * f0 * 4f + 0.2f)
                    + 0.09f * MathF.Sin(twoPi * f0 * 5f)
                    + 0.06f * MathF.Sin(twoPi * f0 * 7f);
                float white = (float)(rng.NextDouble() * 2.0 - 1.0);
                lp += (white - lp) * 0.12f;
                data[i] = Math.Clamp((tone * pulse + lp * 0.30f) * 0.78f, -0.95f, 0.95f);
            }
            return CreateClip("MP_MotorDiesel", data);
        }

        static AudioClip BuildBusHornLoop()
        {
            // 1,0 s em laço contínuo de buzina pneumática dupla de ônibus (F4 349 Hz + A4 440 Hz com harmônicos metálicos).
            int samples = SampleRate;
            var data = new float[samples];
            const float f1 = 349f;
            const float f2 = 440f;
            for (int i = 0; i < samples; i++)
            {
                float t = i / (float)SampleRate;
                float w1 = MathF.PI * 2f * f1 * t;
                float w2 = MathF.PI * 2f * f2 * t;
                float horn1 = 0.45f * MathF.Sin(w1) + 0.26f * MathF.Sin(w1 * 2f) + 0.16f * MathF.Sin(w1 * 3f) + 0.09f * MathF.Sin(w1 * 4f);
                float horn2 = 0.42f * MathF.Sin(w2) + 0.24f * MathF.Sin(w2 * 2f) + 0.14f * MathF.Sin(w2 * 3f) + 0.08f * MathF.Sin(w2 * 4f);
                data[i] = Math.Clamp((horn1 + horn2) * 0.48f, -0.95f, 0.95f);
            }
            return CreateClip("MP_Buzina", data);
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
                data[i] = Math.Clamp(band * env * 0.85f, -0.95f, 0.95f);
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
                data[i] = wave * env * 0.55f;
            }
            return CreateClip("MP_BipRe", data);
        }

        static AudioClip CreateClip(string name, float[] samples)
        {
            AudioClip clip = AudioClip.Create(name, samples.Length, 1, SampleRate, false);
            clip.SetData(new Il2CppStructArray<float>(samples), 0);
            clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
            UnityEngine.Object.DontDestroyOnLoad(clip);
            return clip;
        }

        public void Dispose()
        {
            _disposed = true;
            foreach (VehicleSoundSet set in _byVehicle.Values)
            {
                foreach (AudioClip clip in set.OwnedClips)
                    if (clip != null && !clip.WasCollected) UnityEngine.Object.Destroy(clip);
                set.OwnedClips.Clear();
            }
            _byVehicle.Clear();
            _trafficEngines = null;
            Destroy(ref _fallbackEngine);
            Destroy(ref _fallbackHorn);
            Destroy(ref _fallbackDoorAir);
            Destroy(ref _fallbackBrakeAir);
            Destroy(ref _reverseBeep);
        }

        static void Destroy(ref AudioClip? clip)
        {
            if (clip != null && !clip.WasCollected) UnityEngine.Object.Destroy(clip);
            clip = null;
        }
    }

    /// <summary>
    /// Fontes de som 3D espacializadas de um fantoche remoto: motor (real do mod quando disponível, com camada de
    /// marcha lenta + aceleração), buzina contínua, chiado de portas/freio de estacionamento e bip de ré.
    /// </summary>
    internal sealed class PuppetAudio : IDisposable
    {
        const float MaxAudibleMetres = 115f;
        const float ReverseBeepIntervalSeconds = 0.8f;

        readonly PuppetAudioLibrary _library;
        readonly string _vehicleId;
        readonly Transform _engineHost;
        readonly Transform _effectsHost;
        VehicleSoundSet? _sounds;
        AudioSource? _engineSource;
        AudioSource? _engineRevSource;
        AudioSource? _hornSource;
        AudioSource? _fxSource;
        bool _hasPrevState;
        byte _prevDoorsMask;
        bool _prevParkingBrake;
        float _smoothedPitch = 0.90f;
        float _smoothedVolume;
        float _smoothedRevVolume;
        float _nextReverseBeep;

        internal PuppetAudio(PuppetAudioLibrary library, string vehicleId, Transform engineHost, Transform effectsHost)
        {
            _library = library;
            _vehicleId = vehicleId;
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
                PauseIfPlaying(_engineSource);
                PauseIfPlaying(_engineRevSource);
                StopIfPlaying(_hornSource);
                _hasPrevState = true;
                _prevDoorsMask = state.DoorsOpenMask;
                _prevParkingBrake = (state.Extras & VehicleExtras.ParkingBrake) != 0;
                return;
            }

            EnsureSources();
            float cabinFactor = Vista.Interna ? 0.65f : 1f;
            float volScale = master * cabinFactor;
            float dt = Math.Max(0.01f, deltaSeconds);

            float speedMs = state.Sections.Count > 0 ? state.Sections[0].Velocity.Length() : 0f;
            float speedKmh = speedMs * 3.6f;
            bool engineOn = (state.Extras & VehicleExtras.EngineOn) != 0 || speedKmh > 2f;
            float rpmRatio = VirtualRpmRatio(speedKmh);

            if (_engineSource != null && !_engineSource.WasCollected)
            {
                if (engineOn)
                {
                    bool hasRev = _engineRevSource != null && !_engineRevSource.WasCollected;
                    float targetPitch = hasRev
                        ? 0.92f + rpmRatio * 0.45f
                        : 0.85f + rpmRatio * 0.85f;
                    float targetIdleVol = (hasRev ? (0.58f - rpmRatio * 0.25f) : (0.52f + rpmRatio * 0.38f)) * volScale;
                    float lerp = Math.Min(1f, dt * 8f);
                    _smoothedPitch = Mathf.Lerp(_smoothedPitch, targetPitch, lerp);
                    _smoothedVolume = Mathf.Lerp(_smoothedVolume, targetIdleVol, lerp);
                    _engineSource.pitch = _smoothedPitch;
                    _engineSource.volume = _smoothedVolume;
                    if (!_engineSource.isPlaying) _engineSource.Play();

                    if (hasRev)
                    {
                        float targetRevVol = (0.12f + rpmRatio * 0.72f) * volScale;
                        _smoothedRevVolume = Mathf.Lerp(_smoothedRevVolume, targetRevVol, lerp);
                        _engineRevSource!.pitch = 0.75f + rpmRatio * 0.75f;
                        _engineRevSource.volume = _smoothedRevVolume;
                        if (!_engineRevSource.isPlaying) _engineRevSource.Play();
                    }
                }
                else
                {
                    float fade = Math.Min(1f, dt * 10f);
                    _smoothedVolume = Mathf.Lerp(_smoothedVolume, 0f, fade);
                    _engineSource.volume = _smoothedVolume;
                    if (_smoothedVolume < 0.01f && _engineSource.isPlaying) _engineSource.Stop();

                    if (_engineRevSource != null && !_engineRevSource.WasCollected)
                    {
                        _smoothedRevVolume = Mathf.Lerp(_smoothedRevVolume, 0f, fade);
                        _engineRevSource.volume = _smoothedRevVolume;
                        if (_smoothedRevVolume < 0.01f && _engineRevSource.isPlaying) _engineRevSource.Stop();
                    }
                }
            }

            // Buzina contínua: toca enquanto o jogador remoto segurar a buzina.
            bool horn = (state.Extras & VehicleExtras.Horn) != 0;
            if (_hornSource != null && !_hornSource.WasCollected)
            {
                if (horn)
                {
                    _hornSource.volume = 0.88f * volScale;
                    if (!_hornSource.isPlaying) _hornSource.Play();
                }
                else if (_hornSource.isPlaying)
                {
                    _hornSource.Stop();
                }
            }

            if (_fxSource != null && !_fxSource.WasCollected)
            {
                bool parking = (state.Extras & VehicleExtras.ParkingBrake) != 0;
                if (_hasPrevState)
                {
                    if (state.DoorsOpenMask != _prevDoorsMask && _sounds?.Door is { } doorClip)
                        _fxSource.PlayOneShot(doorClip, 0.75f * volScale);
                    if (parking != _prevParkingBrake && _sounds?.Brake is { } brakeClip)
                        _fxSource.PlayOneShot(brakeClip, 0.70f * volScale);
                }
                _prevDoorsMask = state.DoorsOpenMask;
                _prevParkingBrake = parking;
                _hasPrevState = true;

                if ((state.Lights & LightFlags.Reverse) != 0 && timeSeconds >= _nextReverseBeep && _library.ReverseBeep is { } beep)
                {
                    _fxSource.PlayOneShot(beep, 0.55f * volScale);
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
            _sounds ??= _library.For(_vehicleId);
            AudioMixerGroup? mixer = FindGameMixerGroup();

            if (_engineSource == null && _engineHost != null && !_engineHost.WasCollected && _sounds.EngineIdle is { } idleClip)
            {
                _engineSource = Configure3D(_engineHost.gameObject.AddComponent<AudioSource>(), mixer, priority: 32, minDist: 8f, maxDist: 115f);
                _engineSource.clip = idleClip;
                _engineSource.loop = true;
                _engineSource.playOnAwake = false;
                _engineSource.volume = 0f;
            }
            if (_engineRevSource == null && _engineHost != null && !_engineHost.WasCollected && _sounds.EngineRev is { } revClip)
            {
                _engineRevSource = Configure3D(_engineHost.gameObject.AddComponent<AudioSource>(), mixer, priority: 34, minDist: 8f, maxDist: 115f);
                _engineRevSource.clip = revClip;
                _engineRevSource.loop = true;
                _engineRevSource.playOnAwake = false;
                _engineRevSource.volume = 0f;
            }
            if (_hornSource == null && _effectsHost != null && !_effectsHost.WasCollected && _sounds.Horn is { } hornClip)
            {
                _hornSource = Configure3D(_effectsHost.gameObject.AddComponent<AudioSource>(), mixer, priority: 20, minDist: 12f, maxDist: 140f);
                _hornSource.clip = hornClip;
                _hornSource.loop = true;
                _hornSource.playOnAwake = false;
                _hornSource.volume = 0f;
            }
            if (_fxSource == null && _effectsHost != null && !_effectsHost.WasCollected)
            {
                _fxSource = Configure3D(_effectsHost.gameObject.AddComponent<AudioSource>(), mixer, priority: 40, minDist: 7f, maxDist: 90f);
                _fxSource.loop = false;
                _fxSource.playOnAwake = false;
            }
        }

        static AudioMixerGroup? FindGameMixerGroup()
        {
            Transform? root = Veiculo.Raiz;
            if (root == null || root.WasCollected) return null;
            foreach (AudioSource src in root.GetComponentsInChildren<AudioSource>(true))
            {
                if (src != null && src.outputAudioMixerGroup != null) return src.outputAudioMixerGroup;
            }
            return null;
        }

        // Prioridade baixa numérica (20..40) evita que as ~40 camadas de som do ônibus local silenciem o fantoche no limite de vozes do Unity.
        static AudioSource Configure3D(AudioSource source, AudioMixerGroup? mixer, int priority, float minDist, float maxDist)
        {
            source.spatialBlend = 1f;
            source.rolloffMode = AudioRolloffMode.Logarithmic;
            source.minDistance = minDist;
            source.maxDistance = maxDist;
            source.dopplerLevel = 0.2f;
            source.priority = priority;
            if (mixer != null) source.outputAudioMixerGroup = mixer;
            return source;
        }

        static void PauseIfPlaying(AudioSource? source)
        {
            if (source != null && !source.WasCollected && source.isPlaying) source.Pause();
        }

        static void StopIfPlaying(AudioSource? source)
        {
            if (source != null && !source.WasCollected && source.isPlaying) source.Stop();
        }

        public void Dispose()
        {
            DestroySource(ref _engineSource);
            DestroySource(ref _engineRevSource);
            DestroySource(ref _hornSource);
            DestroySource(ref _fxSource);
        }

        static void DestroySource(ref AudioSource? source)
        {
            if (source != null && !source.WasCollected)
            {
                source.Stop();
                UnityEngine.Object.Destroy(source);
            }
            source = null;
        }
    }
}
