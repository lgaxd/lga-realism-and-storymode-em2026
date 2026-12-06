using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace RealismOverhaul.Infrastructure;

/// Writes into the game's own arrays the way the game does. Il2CppInterop's array indexer stores
/// a new string's pointer without the GC's write barrier, so Unity's incremental GC may free the
/// string while the array still holds it, and reading it later crashes the runtime.
public static class Il2CppWrite
{
    public static void SetString(Il2CppStringArray a, int i, string value)
    {
        if ((uint)i >= (uint)a.Length) throw new ArgumentOutOfRangeException(nameof(i));
        var at = a.Pointer + 4 * IntPtr.Size + i * IntPtr.Size; // after klass, monitor, bounds, length
        IL2CPP.il2cpp_gc_wbarrier_set_field(a.Pointer, at, IL2CPP.ManagedStringToIl2Cpp(value));
    }

    /// A new game string array holding `values`, every element written through the barrier.
    public static Il2CppStringArray Strings(IReadOnlyList<string> values)
    {
        var a = new Il2CppStringArray(values.Count);
        for (var i = 0; i < values.Count; i++) SetString(a, i, values[i]);
        return a;
    }
}
