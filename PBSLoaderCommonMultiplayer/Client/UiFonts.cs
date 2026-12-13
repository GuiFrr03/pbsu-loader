using System;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Cria fontes dinâmicas do sistema no IL2CPP do Proton Bus 307 usando a icall nativa
    /// <c>UnityEngine.Font::Internal_CreateDynamicFont</c> (mesma técnica do <c>Theme</c> da interface comum),
    /// evitando a falha silenciosa de <c>Font.CreateDynamicFontFromOSFont</c> que caía em <c>Arial.ttf</c> sem atlas.
    /// </summary>
    internal static class UiFonts
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate void CreateDynamicFontFn(IntPtr self, IntPtr names, int size);

        static CreateDynamicFontFn? _createDynamicFont;

        internal static Font? CreateOsFont(string[] names, int size)
        {
            try
            {
                _createDynamicFont ??= IL2CPP.ResolveICall<CreateDynamicFontFn>("UnityEngine.Font::Internal_CreateDynamicFont");
                IntPtr ptr = IL2CPP.il2cpp_object_new(Il2CppClassPointerStore<Font>.NativeClassPtr);
                if (ptr == IntPtr.Zero) return null;
                _createDynamicFont(ptr, new Il2CppStringArray(names).Pointer, size);
                var font = new Font(ptr) { hideFlags = HideFlags.DontUnloadUnusedAsset };
                UnityEngine.Object.DontDestroyOnLoad(font);
                return font;
            }
            catch
            {
                return null;
            }
        }
    }
}
