using System;
using System.Linq;
using System.Runtime.InteropServices;

namespace ModernUser
{
    /// <summary>
    /// Lookups of reflection that name native-sized integers through typeof, as a parameter type,
    /// a type argument, a class and the element of an array's class. The decompiler reads
    /// System.IntPtr and System.UIntPtr as nint and nuint all through an assembly built for .NET 7
    /// or later, and as the classes in a build for an older framework; the Harmony tests read these
    /// lookups.
    /// </summary>
    public static class NativeLookups
    {
        public static void Use()
        {
            typeof(Marshal).GetMethod("ReadByte", new[] { typeof(nint) });
            typeof(Action).GetConstructor(new[] { typeof(object), typeof(IntPtr) });
            typeof(Enumerable).GetMethod("Empty").MakeGenericMethod(typeof(nuint));
            typeof(nint).GetMethod("Parse", new[] { typeof(string) });
            typeof(nint[]).GetMethod("Clone");
        }
    }
}
