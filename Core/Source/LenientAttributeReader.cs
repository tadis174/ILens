using System.Collections.Immutable;
using System.Reflection.Metadata;

namespace ILens;

/// <summary>
/// Decodes a type's or method's custom attributes straight from metadata, tolerating the one
/// failure that defeats ILSpy's high-level <c>IAttribute.FixedArguments</c>: a
/// constructor argument whose enum type lives in a referenced assembly that the
/// scanned module's type system can't resolve.
///
/// ILSpy's <c>CustomAttribute.DecodeValue</c> hands the blob to a type provider
/// whose <c>GetUnderlyingEnumType</c> throws <c>EnumUnderlyingTypeResolveException</c>
/// for such an enum, and the catch discards the <em>entire</em> argument list —
/// so <c>[HarmonyPatch(typeof(X), MethodType.Constructor, ...)]</c> decodes to
/// nothing. This reader uses its own provider whose
/// <c>GetUnderlyingEnumType</c> simply assumes <c>Int32</c>, so the decode
/// succeeds. That is correct for the enums of the attributes the scanner reads
/// through it, <c>[HarmonyPatch]</c>, <c>[HarmonyDelegate]</c> and
/// <c>[HarmonyInfix]</c>: every enum in the namespace HarmonyLib is an int
/// (checked on Harmony 2.4.1, and InnerTargetKind on 3.0.0-rc.7). It is not a
/// rule for attributes at large, whose enums of other widths
/// <see cref="AttributeArgumentReader"/> reads. Everything read here (TypeRefs,
/// the value blob, the constructor signature) lives in the scanned module
/// itself; the referenced enum's defining assembly never has to be loaded.
/// </summary>
/// <remarks>
/// Library behavior, read in ICSharpCode.Decompiler 11.2.0.10050:
/// <c>CustomAttribute.DecodeValue</c> discards the whole argument list as described. The case:
/// FindHarmonyDependencies_OnTheFixture_ListsEveryDependencyByTarget in HarmonyTests.
/// </remarks>
public static class LenientAttributeReader
{
    /// <summary>One decoded fixed argument. <see cref="ArgType"/> is the rendered
    /// parameter type (e.g. <c>System.Type</c>, <c>System.Type[]</c>,
    /// <c>HarmonyLib.MethodType</c>); <see cref="Value"/> is the reflection name the
    /// attribute's bytes hold for a <c>typeof</c>, assembly qualifiers included, an
    /// <c>IReadOnlyList&lt;string&gt;</c> of such names for a type array, an <c>IReadOnlyList&lt;object&gt;</c> of
    /// the elements' values for any other array, such as boxed <c>int</c>s for an enum
    /// array, a boxed <c>int</c> for an enum, or the raw scalar otherwise.</summary>
    public sealed record LenientArg(string ArgType, object Value);

    public sealed record DecodedAttribute(
        string AttributeTypeName, IReadOnlyList<LenientArg> FixedArguments);

    /// <summary>
    /// Decode every custom attribute of one type or method. Attributes whose value
    /// blob is malformed are skipped rather than aborting the whole list.
    /// </summary>
    public static IReadOnlyList<DecodedAttribute> ReadAttributes(
        MetadataReader metadata, CustomAttributeHandleCollection attributes)
    {
        var provider = new StringTypeProvider();
        var results = new List<DecodedAttribute>();

        foreach (var attrHandle in attributes)
        {
            var attr = metadata.GetCustomAttribute(attrHandle);
            var attrTypeName = GetAttributeTypeName(metadata, attr.Constructor);
            if (attrTypeName == null) continue;

            CustomAttributeValue<string> value;
            try
            {
                value = attr.DecodeValue(provider);
            }
            catch (System.BadImageFormatException)
            {
                continue;
            }

            var args = new List<LenientArg>(value.FixedArguments.Length);
            foreach (var a in value.FixedArguments)
                args.Add(new LenientArg(a.Type, ArgValue(a)));
            results.Add(new DecodedAttribute(attrTypeName, args));
        }

        return results;
    }

    /// <summary>
    /// A decoded argument's value: a type array becomes a list of the reflection names its bytes
    /// hold, any other array a list of its elements' values, and every other value, a type's
    /// reflection name among them, passes through unchanged. The scanner writes a reflection name
    /// as ILens writes types (<see cref="HarmonyDependencyScanner.TextTypeName"/>).
    /// </summary>
    private static object ArgValue(CustomAttributeTypedArgument<string> a)
    {
        if (a.Value is not ImmutableArray<CustomAttributeTypedArgument<string>> elements)
            return a.Value;
        return a.Type == "System.Type[]"
            ? elements.Select(e => e.Value as string).ToList()
            : elements.Select(e => e.Value).ToList();
    }

    private static string GetAttributeTypeName(MetadataReader metadata, EntityHandle ctor)
    {
        return ctor.Kind switch
        {
            HandleKind.MemberReference =>
                TypeNameFromHandle(metadata,
                    metadata.GetMemberReference((MemberReferenceHandle)ctor).Parent),
            HandleKind.MethodDefinition =>
                TypeNameFromHandle(metadata,
                    metadata.GetMethodDefinition((MethodDefinitionHandle)ctor).GetDeclaringType()),
            _ => null,
        };
    }

    private static string TypeNameFromHandle(MetadataReader metadata, EntityHandle handle)
    {
        switch (handle.Kind)
        {
            case HandleKind.TypeReference:
                var tr = metadata.GetTypeReference((TypeReferenceHandle)handle);
                return Combine(metadata.GetString(tr.Namespace), metadata.GetString(tr.Name));
            case HandleKind.TypeDefinition:
                var td = metadata.GetTypeDefinition((TypeDefinitionHandle)handle);
                return Combine(metadata.GetString(td.Namespace), metadata.GetString(td.Name));
            default:
                return null;
        }
    }

    private static string Combine(string ns, string name) =>
        string.IsNullOrEmpty(ns) ? name : ns + "." + name;

    /// <summary>
    /// Type provider for <c>CustomAttribute.DecodeValue</c> that renders types as
    /// strings and — crucially — never throws on an unresolvable enum: it assumes
    /// an <c>Int32</c> backing for any enum, which is what ILSpy's strict provider
    /// refuses to do.
    /// </summary>
    private sealed class StringTypeProvider : ICustomAttributeTypeProvider<string>
    {
        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode switch
        {
            PrimitiveTypeCode.Boolean => "System.Boolean",
            PrimitiveTypeCode.Char    => "System.Char",
            PrimitiveTypeCode.SByte   => "System.SByte",
            PrimitiveTypeCode.Byte    => "System.Byte",
            PrimitiveTypeCode.Int16   => "System.Int16",
            PrimitiveTypeCode.UInt16  => "System.UInt16",
            PrimitiveTypeCode.Int32   => "System.Int32",
            PrimitiveTypeCode.UInt32  => "System.UInt32",
            PrimitiveTypeCode.Int64   => "System.Int64",
            PrimitiveTypeCode.UInt64  => "System.UInt64",
            PrimitiveTypeCode.Single  => "System.Single",
            PrimitiveTypeCode.Double  => "System.Double",
            PrimitiveTypeCode.String  => "System.String",
            PrimitiveTypeCode.Object  => "System.Object",
            _ => typeCode.ToString(),
        };

        public string GetSystemType() => "System.Type";

        public bool IsSystemType(string type) => type == "System.Type";

        public string GetSZArrayType(string elementType) => elementType + "[]";

        public string GetTypeFromDefinition(
            MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
        {
            var td = reader.GetTypeDefinition(handle);
            return Combine(reader.GetString(td.Namespace), reader.GetString(td.Name));
        }

        public string GetTypeFromReference(
            MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            var tr = reader.GetTypeReference(handle);
            return Combine(reader.GetString(tr.Namespace), reader.GetString(tr.Name));
        }

        public string GetTypeFromSerializedName(string name) => name;

        // The fix: assume Int32 rather than resolving (and throwing on) the enum.
        public PrimitiveTypeCode GetUnderlyingEnumType(string type) => PrimitiveTypeCode.Int32;
    }
}
