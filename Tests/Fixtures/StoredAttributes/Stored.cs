using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Permissions;

[assembly: AssemblyVersion("3.2.1.0")]
[assembly: AssemblyFlags(AssemblyNameFlags.Retargetable)]
[assembly: AssemblyAlgorithmId(System.Configuration.Assemblies.AssemblyHashAlgorithm.SHA256)]
[assembly: TypeForwardedTo(typeof(System.Text.StringBuilder))]
[assembly: SecurityPermission(SecurityAction.RequestMinimum, Execution = true)]

namespace StoredAttributes
{
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    public struct Packed
    {
        public byte First;
        public int Second;
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    public struct Sized
    {
        [FieldOffset(4)]
        public int Second;
    }

    // The layout a struct has without the attribute, so nothing in the assembly shows it.
    [StructLayout(LayoutKind.Sequential)]
    public struct Plain
    {
        public int Only;
    }

    // The compiler gives a struct without fields a layout of size 1.
    public struct Empty { }

    [StructLayout(LayoutKind.Sequential, Size = 4)]
    public struct EmptySized { }

    // Its size of 1 is the attribute's, since the compiler gives a struct with a field none.
    [StructLayout(LayoutKind.Sequential, Size = 1)]
    public struct OneByte
    {
        public byte Only;
    }

    // The compiler gives the constructor implementation flags of its own.
    [ComImport, Guid("5D2F3A54-7C1B-4E0B-9A56-3F1C8E7D2B90")]
    public class Imported
    {
        [MethodImpl(MethodImplOptions.InternalCall)]
        public extern void Call();
    }

    public class Native
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public byte[] Buffer;

        [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_I4)]
        public int[] Items;

        [DllImport("native", SetLastError = true, CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        public static extern int WithError();

        // Mark's construction is named by a row of its own, which a test damages.
        [Mark<int>]
        [DllImport("native")]
        public static extern int WithoutError();

        public void Take([MarshalAs(UnmanagedType.LPWStr)] string text) { }

        [return: MarshalAs(UnmanagedType.Bool)]
        public bool Give() => true;

        public void Default([Optional, DefaultParameterValue(3)] ref int count) { }

        public void Read([In] ref int value) { }

        // The compiler sets the flag of [In] on both parameters.
        public virtual void ReadOnly(in int value, ref readonly int other) { }

        [SpecialName]
        public void Special() { }

        [SpecialName]
        public event Action Changed { add { } remove { } }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Apart() { }

        [MethodImpl(MethodImplOptions.InternalCall, MethodCodeType = MethodCodeType.Runtime)]
        public static extern void Inside();

        public string Describe() => new object().ToString();
    }

    [SecurityPermission(SecurityAction.Demand, SkipVerification = true)]
    public class Guarded
    {
        [SecurityPermission(SecurityAction.Assert, Assertion = true, Flags = SecurityPermissionFlag.Execution)]
        public void Run() { }
    }

    public class Unmarked { }

    public class MarkAttribute<T> : Attribute { }

    // A security attribute of the assembly's own, which sets a field and an inherited property.
    public class RolePermissionAttribute : CodeAccessSecurityAttribute
    {
        public string Role;

        public RolePermissionAttribute(SecurityAction action) : base(action) { }

        public override System.Security.IPermission CreatePermission() => null;
    }

    [RolePermission(SecurityAction.Demand, Role = "reader", Unrestricted = true)]
    public class Restricted { }
}

namespace System.Runtime.InteropServices
{
    // The compiler knows the attribute by its name, so it stores this one as it stores the
    // framework's, and the assembly stands for the library that defines the attribute.
    public sealed class StructLayoutAttribute : Attribute
    {
        public int Pack;
        public int Size;
        public CharSet CharSet;

        public StructLayoutAttribute(LayoutKind layoutKind) { }

        public static StructLayoutAttribute Make() => new StructLayoutAttribute(LayoutKind.Auto) { Pack = 4 };
    }
}
