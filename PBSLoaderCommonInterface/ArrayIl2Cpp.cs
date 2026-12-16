using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace PBSLoaderCommonInterface
{
    // Ponteiros nativos de um array do Il2Cpp sem criar um wrapper por elemento. Cada wrapper tem um finalizador que libera
    // um handle no Il2Cpp depois da coleta .NET, e milhares deles na fila travam o jogo por centenas de ms.
    internal static class ArrayIl2Cpp
    {
        // Cabeçalho de Il2CppArray no x64: klass, monitor, bounds e max_length, um ponteiro cada.
        static readonly int InicioDosElementos = 4 * IntPtr.Size;
        static bool _layoutConferido, _layoutConfere;

        // false: o layout não bateu com o do Il2CppInterop na primeira conferência, e quem chamou usa o caminho com wrappers.
        internal static bool LerPonteiros<T>(Il2CppArrayBase<T> array, List<IntPtr> em) where T : Il2CppObjectBase
        {
            em.Clear();
            if (array == null) return true;
            int total = array.Length;
            if (total == 0) return true;
            IntPtr inicio = array.Pointer + InicioDosElementos;
            if (!_layoutConferido)
            {
                var primeiro = array[0];
                _layoutConfere = primeiro != null && primeiro.Pointer == Marshal.ReadIntPtr(inicio);
                _layoutConferido = true;
                if (!_layoutConfere) MelonLoader.MelonLogger.Warning("[ArrayIl2Cpp] layout do array diferente do esperado; varreduras voltam a criar wrappers");
            }
            if (!_layoutConfere) return false;
            for (int i = 0; i < total; i++) em.Add(Marshal.ReadIntPtr(inicio, i * IntPtr.Size));
            GC.KeepAlive(array);
            return true;
        }
    }
}
