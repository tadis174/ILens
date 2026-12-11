using System.ComponentModel;
using ICSharpCode.Decompiler.TypeSystem;
using ModelContextProtocol.Server;

namespace ILens.Tools;

[McpServerToolType]
public static class FindMethodsTool
{
    [McpServerTool(Name = "find_methods", ReadOnly = true),
     Description("Find methods by signature across the assembly, or list one type's methods with type_name. " +
        "One line per method, sorted: static when it is, then Type.Method(parameter types) → return type, " +
        "the form decompile and analyze take. Constructors are named .ctor and operators op_*. Property and " +
        "event accessors are left out; decompile and analyze reach one by its IL name, such as get_Count.")]
    public static string FindMethods(
        AssemblyHostRegistry registry,
        [Description(ParameterDescriptions.Assembly)] string assembly,
        [Description(ParameterDescriptions.NameContains)] string name_contains = null,
        [Description(ParameterDescriptions.ReturnType)] string return_type = null,
        [Description(ParameterDescriptions.ParameterTypes)] string[] parameter_types = null,
        [Description(ParameterDescriptions.ParameterCount)] int? parameter_count = null,
        [Description(ParameterDescriptions.Namespace)] string @namespace = null,
        [Description(ParameterDescriptions.TypeName)] string type_name = null,
        [Description("Case-insensitive substring of the declaring type's name, without namespace; cannot be combined with type_name.")] string type_name_contains = null,
        [Description(ParameterDescriptions.Accessibility)] AccessibilityFilter accessibility = AccessibilityFilter.PublicProtected,
        [Description(ParameterDescriptions.IncludeCompilerGenerated)] bool include_compiler_generated = false,
        [Description(ParameterDescriptions.Limit)] int limit = ListOutput.DefaultLimit)
    {
        parameter_types = TypeMatcher.SplitPatterns(parameter_types);
        SymbolResolver.ValidateDisambiguationArgs(parameter_count, parameter_types);

        if (!string.IsNullOrEmpty(type_name) && !string.IsNullOrEmpty(type_name_contains))
            throw new ArgumentException(
                $"{nameof(type_name)} and {nameof(type_name_contains)} are mutually exclusive — " +
                $"{nameof(type_name)} is an exact fully qualified name, {nameof(type_name_contains)} is a " +
                "substring of the short name. Pass whichever one you mean.");

        using var lease = registry.GetOrLoad(assembly);
        var host = lease.Host;

        // Resolve up front so a name that matches no type or namespace is an error, not an
        // empty result. An exact name asserts the type or namespace exists, so answering a
        // misspelling with "No methods" would read as "there are no such methods" — a wrong
        // answer wearing the shape of a right one. A substring matching nothing is a
        // legitimate empty result, so type_name_contains gets no such check.
        var resolvedDeclaringType = string.IsNullOrEmpty(type_name)
            ? null
            : host.Resolver.ResolveType(type_name);
        if (!string.IsNullOrEmpty(@namespace))
            host.Resolver.RequireNamespace(@namespace);

        // A generated type named here is listed whatever the switch says: it was asked for by
        // name, and an empty answer would read as "it has no methods". The global type's methods
        // are judged by their own names.
        var includeGenerated = include_compiler_generated
            || (resolvedDeclaringType != null && CompilerGeneratedFilter.IsGeneratedWhole(resolvedDeclaringType));

        var leftOut = new LeftOut();
        var matches = ScanAssembly(host, name_contains, return_type, parameter_types,
            parameter_count, @namespace, resolvedDeclaringType, type_name_contains,
            accessibility, includeGenerated, leftOut);

        return FormatResults(matches, limit, ListOutput.Notes(
            ListOutput.NotShown(leftOut, accessibility, matches.Count == 0), host.NotCheckedDeclarations));
    }

    private static List<IMethod> ScanAssembly(
        AssemblyHost host,
        string name_contains,
        string return_type,
        string[] parameter_types,
        int? parameter_count,
        string @namespace,
        ITypeDefinition resolvedDeclaringType,
        string type_name_contains,
        AccessibilityFilter accessibility,
        bool includeGenerated,
        LeftOut leftOut)
    {
        var matches = new List<IMethod>();
        var nameFilter = NameFilter.Of(name_contains);
        var typeNameFilter = NameFilter.Of(type_name_contains);

        foreach (var typeDef in host.TypeSystem.MainModule.TypeDefinitions)
        {
            if (!string.IsNullOrEmpty(@namespace) && typeDef.Namespace != @namespace)
                continue;
            // By identity, not FullName, which same-named generic types share.
            if (resolvedDeclaringType != null && typeDef.MetadataToken != resolvedDeclaringType.MetadataToken)
                continue;
            if (!typeNameFilter.Matches(typeDef))
                continue;

            foreach (var method in typeDef.DeclaredMethods())
            {
                if (method.IsAccessor)
                    continue;
                if (!nameFilter.Matches(method))
                    continue;

                if (parameter_count.HasValue && method.Parameters.Count != parameter_count.Value)
                    continue;

                if (parameter_types != null)
                {
                    if (method.Parameters.Count != parameter_types.Length) continue;
                    var paramsOk = true;
                    for (int i = 0; i < parameter_types.Length; i++)
                    {
                        if (!TypeMatcher.Matches(method.Parameters[i].Type, parameter_types[i]))
                        {
                            paramsOk = false;
                            break;
                        }
                    }
                    if (!paramsOk) continue;
                }

                if (!string.IsNullOrEmpty(return_type) && !TypeMatcher.Matches(method.ReturnType, return_type))
                    continue;

                // The two default filters come last, so that what they leave out of the
                // question's matches can be counted.
                if (leftOut.Admits(accessibility.Permits(method.Accessibility),
                        !includeGenerated && CompilerGeneratedFilter.IsCompilerGenerated(method)))
                    matches.Add(method);
            }
        }

        return matches;
    }

    /// <summary>
    /// One line per method in the reference form the other tools print and take, without
    /// parameter names, so a line copied into parameter_types matches; static is kept, and so is
    /// the return type, since a search by signature asks about both. A line that would read
    /// alike another method's is written in full, and so is one in which a short name would stand
    /// for two classes, within it, beside its class or among its overloads. Sorted by the reference.
    /// </summary>
    private static string FormatResults(List<IMethod> matches, int limit, string notShown)
    {
        var name = ReferenceFormatter.Distinguishing(matches,
            m => ReferenceFormatter.FormatMethodReference(m, full: false, withReturnType: true),
            m => ReferenceFormatter.FormatMethodReference(m, full: true, withReturnType: true),
            m => ReferenceFormatter.ReferenceNames(ReferenceFormatter.FormatMethodReference(m, full: true, withReturnType: true), m.Name));
        var lines = matches
            .Select(m => (Reference: name(m), Method: m))
            .OrderBy(entry => entry.Reference, StringComparer.Ordinal)
            .Select(entry => $"{(entry.Method.IsStatic ? "static " : "")}{entry.Reference}")
            .ToList();
        return ListOutput.Format(lines, limit, Noun.Regular("method"), notShown: notShown);
    }
}
