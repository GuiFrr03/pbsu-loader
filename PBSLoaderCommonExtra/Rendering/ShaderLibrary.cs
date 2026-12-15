using System.Collections.Generic;
using System.IO;
using MelonLoader;
using PBSLoaderCommonExtra.Core.Rendering;
using UnityEngine;

namespace PBSLoaderCommonExtra.Rendering;

/// <summary>Shaders do Extra, lidos uma vez do AssetBundle embutido na DLL do mod.</summary>
internal sealed class ShaderLibrary
{
    readonly Dictionary<string, Shader> _shaders = new();
    readonly MelonLogger.Instance _log;
    bool _loaded;

    // O bundle fica carregado: descarregá-lo levaria os shaders junto.
    AssetBundle? _bundle;

    public ShaderLibrary(MelonLogger.Instance log) => _log = log;

    public Shader? Find(string name)
    {
        if (!_loaded || _bundle == null || _bundle.WasCollected) Load();
        if (_shaders.TryGetValue(name, out Shader? shader))
        {
            if (shader != null && !shader.WasCollected) return shader;
            // Resources.UnloadUnusedAssets() na troca de rota pode descarregar shaders sem uso; recarrega do bundle.
            Load();
            if (_shaders.TryGetValue(name, out Shader? reloaded) && reloaded != null && !reloaded.WasCollected)
                return reloaded;
        }
        return null;
    }

    void Load()
    {
        _loaded = true;
        _shaders.Clear();
        if (_bundle != null && !_bundle.WasCollected)
        {
            try { _bundle.Unload(false); } catch { }
        }
        _bundle = null;

        using Stream? stream = typeof(ShaderLibrary).Assembly.GetManifestResourceStream(ExtraShaders.BundleResource);
        if (stream is null)
        {
            _log.Error("bundle de shaders não está embutido na DLL");
            return;
        }

        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        _bundle = AssetBundle.LoadFromMemory(memory.ToArray());
        if (_bundle is null)
        {
            _log.Error("bundle de shaders não carregou (versão da Unity diferente?)");
            return;
        }
        _bundle.hideFlags = HideFlags.DontUnloadUnusedAsset;

        foreach (Object asset in _bundle.LoadAllAssets())
        {
            if (asset.TryCast<Shader>() is not { } shader) continue;
            if (!shader.isSupported)
            {
                _log.Warning($"shader {shader.name} não é suportado por esta placa; os materiais ficam como o jogo carregou");
                continue;
            }

            shader.hideFlags = HideFlags.DontUnloadUnusedAsset;
            _shaders[shader.name] = shader;
        }

        _log.Msg($"{_shaders.Count} shader(s) do Extra carregado(s)");
    }
}
