using System.ComponentModel;
using System.Reflection.Metadata;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using ModelContextProtocol.Server;

namespace ILens.Tools;

[McpServerToolType]
public static class AnalyzeTool
{
    [McpServerTool(Name = "analyze", ReadOnly = true),
     Description("Run cross-reference analysis on a type or member. " +
        "Omit member_name to analyze the type itself.\n" +
        "Valid kinds by symbol category:\n" +
        "  Type:     used_by, instantiated_by, exposed_by, extension_methods, applied_to, implemented_by\n" +
        "  Method:   used_by, call_sites, overridden_by, implemented_by, uses, implements\n" +
        "  Property: used_by, read_by, assigned_by, uses, overridden_by, implemented_by, implements\n" +
        "  Field:    read_by, assigned_by\n" +
        "  Event:    used_by, overridden_by, implemented_by, implements\n" +
        "call_sites lists every call to a method, beneath the member that makes it, with what it passes, and covers all " +
        "overloads unless a hint selects one. Arguments are matched to parameters as the compiler " +
        "bound them, so named, reordered and omitted arguments are resolved, and a call the IL holds " +
        "but the decompiled C# does not show is reported, not dropped.\n" +
        "uses lists members and the types code names outright, not those of locals or signatures; " +
        "used_by on a type is the full test.\n" +
        "On a property, read_by asks who calls the getter, assigned_by the setter, used_by both, " +
        "and uses what both call; used_by on an event covers its add, remove and invoke accessors. " +
        "read_by, assigned_by and used_by on an auto-property also count code reading or writing its " +
        "backing field, as used_by on a field-like event does its subscriber list, so raise sites are " +
        "reported; uses on a method names such a field as its property or event. The result header " +
        "names what was consulted. read_by on a write-only property, or assigned_by on a read-only one without a " +
        "backing field, is an error, not an empty result.\n" +
        "applied_to requires an attribute type and implemented_by an interface or a member of " +
        "one; each errors otherwise.\n" +
        "A type defined in another assembly is answered from this assembly's references to it: " +
        "every Type kind, and used_by / read_by / assigned_by / call_sites on a member, named on the type that " +
        "declares it. applied_to then cannot check for an attribute, and implemented_by errors only " +
        "when this assembly derives a class from the type.")]
    public static string Analyze(
        AssemblyHostRegistry registry,
        [Description(ParameterDescriptions.Assembly)] string assembly,
        [Description(ParameterDescriptions.TypeName)] string type_name,
        [Description("Analysis kind. See tool description for which kinds apply to which symbol category.")] AnalysisKind kind,
        [Description(ParameterDescriptions.MemberName)] string member_name = null,
        [Description(ParameterDescriptions.ParameterCount)] int? parameter_count = null,
        [Description(ParameterDescriptions.ParameterTypes)] string[] parameter_types = null,
        [Description(ParameterDescriptions.ReturnType)] string return_type = null,
        [Description("With kind call_sites, show only the argument passed for this parameter; overloads without it are left out.")] string parameter_name = null,
        [Description("With parameter_name, keep only the calls whose argument is not provably the parameter's default.")] bool non_default_only = false,
        [Description(ParameterDescriptions.IncludeCompilerGenerated)] bool include_compiler_generated = false,
        [Description(ParameterDescriptions.Limit)] int limit = ListOutput.DefaultLimit)
    {
        var hint = new SymbolResolver.MethodHint(parameter_count, TypeMatcher.SplitPatterns(parameter_types), return_type);
        // A name with the '@' C# writes before a keyword, as a declaration line writes it, means the keyword.
        member_name = SymbolResolver.ReadName(member_name);
        parameter_name = SymbolResolver.ReadName(parameter_name);

        // A parameter that does not apply would otherwise be dropped silently, and the answer to
        // a broader question returned as if it were the one asked.
        if (kind != AnalysisKind.CallSites && (!string.IsNullOrEmpty(parameter_name) || non_default_only))
            throw new ArgumentException(
                $"{nameof(parameter_name)} and {nameof(non_default_only)} apply only to kind " +
                $"'{AnalysisKind.CallSites.ToSchemaName()}'.");
        // call_sites lists every call under the member the decompiled code shows it in, the member
        // around a C# lambda and the generated one that holds F# or Burst code alike, so that a
        // zero proves there is none; leaving generated members out would break that.
        if (kind == AnalysisKind.CallSites && include_compiler_generated)
            throw new ArgumentException(
                $"{nameof(include_compiler_generated)} does not apply to kind " +
                $"'{AnalysisKind.CallSites.ToSchemaName()}'.");
        if (string.IsNullOrEmpty(member_name) && hint.IsGiven)
            throw new ArgumentException(
                $"{nameof(parameter_count)}, {nameof(parameter_types)} and {nameof(return_type)} select a " +
                $"method overload, so they need {nameof(member_name)}.");

        using var lease = registry.GetOrLoad(assembly);
        var host = lease.Host;

        // A reference assembly holds no code, so no name of it can be answered by a kind that
        // reads code, and the check comes before any name is resolved.
        if (host.IsReferenceAssembly && AnalysisDispatch.ReadsCode(kind))
        {
            var others = AnalysisDispatch.ReadingDeclarations().Select(other => other.ToSchemaName()).ToList();
            throw AssemblyHost.ReferenceAssemblyError($"'{kind.ToSchemaName()}' cannot be answered from it",
                $"ask the build the library runs as. {string.Join(", ", others[..^1])} and {others[^1]} " +
                "read declarations alone and answer here.");
        }

        var resolver = host.Resolver;

        // call_sites looks for a method by name, through a type of this assembly as through any
        // other, so a property, field or event of the name does not stand before an extension
        // method there.
        var methodsOnly = kind == AnalysisKind.CallSites;

        // An array has no members of its own in an assembly. The question names one for the
        // extension methods code can call on it: their list, or one of them by name, where a
        // member of System.Array or System.Object that comes first is the question asked through
        // the class that declares it.
        if (resolver.ReadArray(type_name) is { } array)
        {
            if (string.IsNullOrEmpty(member_name))
            {
                if (kind != AnalysisKind.ExtensionMethods)
                    throw SymbolResolver.ArrayNotTaken(type_name);
                var (methods, notCheckedMethods) = resolver.ArrayExtensionMethods(array);
                return Ended(FormatAnswer(kind, array.Display, methods, include_compiler_generated, limit) +
                    (notCheckedMethods is null ? "" : "\n" + notCheckedMethods));
            }
            var found = resolver.FindExtensionThroughArray(array, member_name, hint, methodsOnly);
            if (found.Extension is { } throughArray)
                return Ended(AnalyzeExtension(host, array.Display, throughArray, kind, parameter_name,
                    non_default_only, include_compiler_generated, limit));
            if (found.MemberOwner is { } owner)
                return Analyze(registry, assembly, owner, kind, member_name, parameter_count, parameter_types,
                    return_type, parameter_name, non_default_only, include_compiler_generated, limit);
            throw resolver.ArrayMemberNotFound(array, member_name, hint);
        }

        var (type, external) = resolver.ResolveTypeOrExternal(type_name);
        if (external != null)
        {
            // An extension method this assembly declares for a type of another assembly holds its
            // code here, so it is answered as through its own class; any other member of such a
            // type is known from this assembly's references to it.
            if (!string.IsNullOrEmpty(member_name)
                && resolver.FindExtensionThrough(external, member_name, hint, methodsOnly) is { } extension)
                return Ended(AnalyzeExtension(host, external.Display, extension, kind, parameter_name,
                    non_default_only, include_compiler_generated, limit));
            return Ended(AnalyzeExternal(host, external, kind, member_name, hint, parameter_name, non_default_only,
                include_compiler_generated, limit) +
                NotCheckedStored(host, kind, external.Matches, external.Display, external.LookupNames[0].Name, member_name));
        }

        // call_sites covers every overload of the name unless a hint selects one, so it resolves
        // the name itself rather than through the single-member resolution below.
        if (kind == AnalysisKind.CallSites)
        {
            if (string.IsNullOrEmpty(member_name))
                ValidateKind(kind, SymbolCategory.Type);
            return Ended(CallSiteReport.Format(host, type, member_name, hint, parameter_name, non_default_only, limit) +
                NotCheckedStored(host, kind, type.FullTypeName.Equals, ReferenceFormatter.FormatTypeName(type), type.Name,
                    member_name));
        }

        // Default to type-level analysis; member resolution overrides if member_name is set.
        ISymbol symbol = type;
        var category = SymbolCategory.Type;
        var originSuffix = "";
        if (!string.IsNullOrEmpty(member_name))
        {
            var (resolved, origin, resolvedCategory) = resolver.ResolveMember(type, member_name, hint);
            symbol = resolved;
            category = resolvedCategory;
            originSuffix = " " + origin.Format();
        }

        // An extension method found while a base class of the type was not read may stand where
        // a member of that class would answer, which the last line says.
        var notChecked = symbol is IMethod foundMethod && resolver.ExtensionNotChecked(type, foundMethod) is { } line
            ? "\n" + line
            : "";
        return Ended(Answer(host, type, symbol, category, originSuffix, member => resolver.Namesakes(type, member),
            kind, include_compiler_generated, limit) + notChecked +
            (symbol is ITypeDefinition or IField or IProperty or IMethod { IsConstructor: true }
                    or IMethod { AccessorOwner: IProperty }
                ? NotCheckedStored(host, kind, type.FullTypeName.Equals, ReferenceFormatter.FormatTypeName(type), type.Name,
                    member_name)
                : ""));

        // An answer that read the code of every method of the assembly ends with the line naming
        // those whose code breaks off, since it read nothing past the break. uses reads the code
        // of the method's own parts and names those in Answer. call_sites names the code F#
        // generated apart from its function as the member that holds it, as its lines do. An
        // answer on a reference assembly, which only the kinds that read declarations reach, ends
        // with the line on what such an assembly can leave out.
        string Ended(string answer) =>
            (AnalysisDispatch.ReadsCode(kind) && kind != AnalysisKind.Uses
                && host.NotCheckedBrokenBodies(shownApartAsIs: kind == AnalysisKind.CallSites) is { } notRead
                ? answer + "\n" + notRead
                : answer) +
            (host.NotCheckedDeclarations is { } leftOut ? "\n" + leftOut : "");
    }

    /// <summary>
    /// The lines an answer about an attribute's class, a member of it or an enum it takes ends with
    /// where the assembly can carry that attribute outside the attribute rows
    /// (<see cref="CompilerStoredAttributes"/>) in a way the answer does not show: the constructor
    /// the attribute goes through, which the compiler stores for none of them, a member a security
    /// attribute sets by name, also one of a class that derives from the class asked about, and a
    /// member of the assembly whose attributes cannot be decoded. Empty for any other question.
    /// </summary>
    private static string NotCheckedStored(AssemblyHost host, AnalysisKind kind, Func<FullTypeName, bool> isTheClass,
        string typeDisplay, string simpleTypeName, string member_name)
    {
        if (kind is not (AnalysisKind.AppliedTo or AnalysisKind.UsedBy or AnalysisKind.AssignedBy or AnalysisKind.CallSites))
            return "";
        var isConstructor = member_name == ".ctor" || member_name == simpleTypeName;
        var set = string.IsNullOrEmpty(member_name) || isConstructor
            ? null
            : SetterPropertyOf(member_name) ?? (kind == AnalysisKind.CallSites ? null : member_name);
        // Only an attribute's class, its constructor and the members it sets turn on what carries it.
        if (!string.IsNullOrEmpty(member_name) && !isConstructor && set is null)
            return "";
        var stored = host.FindStoredAttributes(isTheClass);
        var where = $" where {AnalysisKind.AppliedTo.ToSchemaName()} lists ";
        var lines = "";
        if (isConstructor && stored.Carriers.Count > 0)
            lines += $"\nNot checked: whether {typeDisplay} goes through {member_name}{where}it; " +
                "the compiler stores no constructor for it";
        if (set is not null && host.SecurityAttributesWithMembersOf(isTheClass) is { Count: > 0 } security)
            lines += $"\nNot checked: whether {string.Join(", ", security)} {(security.Count == 1 ? "sets" : "set")} " +
                $"{set}{where}{(security.Count == 1 ? "it" : "them")}; ILens does not read what declarative security sets";
        lines += NotDecoded(stored.Unread, "carries", "carry");
        if (kind == AnalysisKind.UsedBy && string.IsNullOrEmpty(member_name))
            lines += NotDecoded(host.FindStoredEnumUses(isTheClass).Unread, "names", "name");
        return lines;

        string NotDecoded(IReadOnlyList<ISymbol> unread, string verb, string pluralVerb)
        {
            if (unread.Count == 0)
                return "";
            var names = unread.Select(member => ReferenceFormatter.FormatSymbol(member))
                .Distinct().Order(StringComparer.Ordinal).ToList();
            var more = names.Count - BrokenBodies.Named;
            return $"\nNot checked: whether {string.Join(", ", names.Take(BrokenBodies.Named))}" +
                $"{(more > 0 ? $" and {more} more" : "")} {(names.Count == 1 ? verb : pluralVerb)} {typeDisplay}; " +
                $"an attribute on {(names.Count == 1 ? "it" : "them")} cannot be decoded";
        }
    }

    /// <summary>
    /// <see cref="Analyze"/> for an extension method found through a type of another assembly or
    /// an array type, <paramref name="typeDisplay"/> (<see cref="SymbolResolver.FindExtensionThrough"/>,
    /// <see cref="SymbolResolver.FindExtensionThroughArray"/>): every kind as for the method asked
    /// for through its own class, named as an extension method found through a type of this
    /// assembly is, with the line that says what the lookup could not read at the end.
    /// </summary>
    private static string AnalyzeExtension(AssemblyHost host, string typeDisplay,
        SymbolResolver.ExtensionThrough extension, AnalysisKind kind, string parameter_name, bool non_default_only,
        bool include_compiler_generated, int limit)
    {
        var notChecked = extension.NotChecked is null ? "" : "\n" + extension.NotChecked;
        if (kind == AnalysisKind.CallSites)
            return CallSiteReport.Format(host, [extension.Method], typeDisplay, _ => extension.Namesakes,
                parameter_name, non_default_only, limit) + notChecked;
        return Answer(host, type: null, extension.Method, SymbolCategory.Method, " " + extension.Origin.Format(),
            _ => extension.Namesakes, kind, include_compiler_generated, limit) + notChecked;
    }

    /// <summary>
    /// The answer to <paramref name="kind"/> about <paramref name="symbol"/>, which the question
    /// resolved to: <paramref name="type"/> itself, or a member found on it with where it was
    /// found, <paramref name="originSuffix"/>. <paramref name="namesakes"/> gives the members a
    /// member's name in the header is told apart from. <paramref name="type"/> serves the
    /// questions about a type alone, so a member found without one passes null.
    /// </summary>
    private static string Answer(AssemblyHost host, ITypeDefinition type, ISymbol symbol, SymbolCategory category,
        string originSuffix, Func<IMember, IEnumerable<IMember>> namesakes, AnalysisKind kind,
        bool include_compiler_generated, int limit)
    {
        ValidateKind(kind, category);

        // A symbol the compiler generated was asked for by name, so what the compiler generated
        // around it belongs to the answer: who instantiates a lambda's class is that class's
        // own static constructor, and leaving it out would read as "nothing does".
        include_compiler_generated |= IsCompilerGenerated(symbol);

        // AppliedTo asks "what is this attribute applied to?" — only meaningful for an
        // Attribute-derived type. ValidateKind checks only the symbol category (Type),
        // not attribute-ness; without this check a non-attribute type would yield an
        // empty result indistinguishable from "applied nowhere".
        // A base class ILens cannot load leaves the check open; the question is then
        // answered, and an empty answer says below that the type was not checked.
        UnreadBase uncheckedBase = null;
        if (kind == AnalysisKind.AppliedTo)
        {
            var (derives, unread) = host.DerivesFromAttribute(type);
            if (!derives && unread is null)
                throw new ArgumentException(
                    $"Analysis kind 'applied_to' requires an attribute type; " +
                    $"{ReferenceFormatter.FormatTypeName(type)} does not derive from System.Attribute.");
            uncheckedBase = unread;
        }

        // ImplementedBy on a type only makes sense for an interface. The same empty-result
        // ambiguity as AppliedTo applies: "implementers of System.String" would silently
        // return nothing.
        if (kind == AnalysisKind.ImplementedBy && category == SymbolCategory.Type
            && type.Kind != TypeKind.Interface)
            throw new ArgumentException(
                $"Analysis kind 'implemented_by' on a type requires an interface; " +
                $"{ReferenceFormatter.FormatTypeName(type)} has kind {type.Kind}.");

        // The same for a member: only a member of an interface is implemented. Asked of a
        // class's virtual member, "No implementations" would read as "nothing fills it in".
        if (kind == AnalysisKind.ImplementedBy
            && symbol is IMember { DeclaringTypeDefinition: { Kind: not TypeKind.Interface } declaredBy } notOfAnInterface)
            throw new ArgumentException(
                $"Analysis kind 'implemented_by' on a member requires a member of an interface; " +
                $"{ReferenceFormatter.FormatSymbol(notOfAnInterface)} is declared by the " +
                $"{declaredBy.Kind.ToString().ToLowerInvariant()} {ReferenceFormatter.FormatTypeName(declaredBy)}." +
                (Overriding.IsVirtual(notOfAnInterface)
                    ? $" '{AnalysisKind.OverriddenBy.ToSchemaName()}' lists its overrides."
                    : ""));

        // The other kinds, such as overridden_by and instantiated_by, get no such check of the
        // symbol beyond its category: their answer can rightly be empty, and a check that
        // misjudged a symbol would refuse a valid question.

        if (symbol is IField field && AccessKindOf(kind) is { } accessKind)
        {
            if (field.IsConst)
                throw ConstantError(kind, field, declaredIn: null);
            var accesses = host.FindFieldAccesses(field, accessKind);
            string notCheckedSets = null;
            // An attribute that sets the field by name writes it, and no method body shows it.
            if (accessKind == FieldAccessScanner.AccessKind.Write)
            {
                var (carriers, undecidedSets) = host.FindNamedArgumentCarriers(field);
                accesses = [.. accesses, .. carriers.Select(carrier => new FieldAccessScanner.Access(carrier, null))];
                notCheckedSets = NotCheckedAttributes(host, undecidedSets,
                    () => host.AttributeToSource(accesses.Select(access => access.Symbol).ToList()), SetsIt);
            }
            var accessListings = AccessListings(host, kind, accesses);
            // A mark names a method that receives the field's address with ref for a parameter
            // whose declaration was not read, as uses names it.
            var keywords = NotCheckedKeywords(host, MarkedMethods(accessListings, include_compiler_generated),
                includeCompilerGenerated: true);
            return FormatAnswer(kind, $"{ReferenceFormatter.FormatSymbol(field)}{originSuffix}",
                accessListings, include_compiler_generated, limit) +
                (keywords is null ? "" : "\n" + keywords) +
                (notCheckedSets is null ? "" : "\n" + notCheckedSets);
        }

        var route = RouteFor(symbol, kind);

        IReadOnlyList<ISymbol> results;
        // What an interface question found, each with the classes that bind it; null for any
        // other kind.
        IReadOnlyList<InterfaceImplementations.Found> bindings = null;
        // What a route found, each with what keeps it uncertain; null where no route answers.
        IReadOnlyList<Listed> listed = null;
        var viaSuffix = "";
        string notChecked = null;
        if (route != null)
        {
            listed = route.Run(host, out var undecidedSets);
            results = listed.Select(result => result.Symbol).ToList();
            notChecked = NotCheckedAttributes(host, undecidedSets, () => results, SetsIt);
            // A mark a backing field's step gives names a method as a field's answer does, and
            // the answer ends with the line on keywords the same way.
            if (NotCheckedKeywords(host, MarkedMethods(listed, include_compiler_generated), includeCompilerGenerated: true)
                is { } keywords)
                notChecked = notChecked is null ? keywords : keywords + "\n" + notChecked;
            viaSuffix = $" (via {string.Join(", ", route.Via)})";
        }
        // Which types implement an interface: AssemblyHost.FindImplementingTypes walks the
        // main module, since ILSpyX ships no analyzer for the question.
        else if (kind == AnalysisKind.ImplementedBy && category == SymbolCategory.Type)
        {
            (results, var passedOver) = host.FindImplementingTypes(type);
            notChecked = UnreadBase.PassedOverLine(passedOver);
        }
        // Both interface questions are answered from the decompiler's type system, which knows
        // the interfaces and the base classes of other assemblies. A type it could not read may
        // declare more, which a list does not show, so the answer says so whatever it found.
        // For implements, such a type can also be a base type of a class below the member's class.
        else if (kind is AnalysisKind.Implements or AnalysisKind.ImplementedBy)
        {
            (bindings, var unread) = kind == AnalysisKind.Implements
                ? host.FindImplementedInterfaceMembers((IMember)symbol)
                : host.FindImplementations((IMember)symbol);
            results = bindings.Select(found => (ISymbol)found.Member).ToList();
            // A class of the assembly whose base types cannot all be read was passed over whole,
            // where a class of another library was read up to the class that was not.
            var passedOver = unread.Where(u => u.Libraries.Contains(UnreadLibrary.Undecodable)).ToList();
            var notRead = unread.Except(passedOver).ToList();
            if (notRead.Count > 0)
                notChecked =
                    $"Not checked: what {string.Join(", ", notRead.Select(u => u.TypeName))} and " +
                    $"{(notRead.Count == 1 ? "its" : "their")} base types declare; " +
                    UnreadLibrary.Reason(notRead.Select(u => (u.TypeName, u.Libraries)));
            if (UnreadBase.PassedOverLine(passedOver) is { } passedOverLine)
                notChecked = notChecked is null ? passedOverLine : notChecked + "\n" + passedOverLine;
        }
        // Who overrides a member: AssemblyHost.FindOverrides walks the main module.
        else if (kind == AnalysisKind.OverriddenBy && symbol is IMember overridden)
        {
            (results, var passedOver) = host.FindOverrides(overridden);
            notChecked = UnreadBase.PassedOverLine(passedOver);
        }
        else
        {
            results = Ask(host, kind, symbol, out var undecided);
            notChecked = NotCheckedAttributes(host, undecided, () => results, symbol is ITypeDefinition ? NamesIt : SetsIt);
        }

        // A method whose declaration was not read is listed with ref for every parameter it
        // takes by reference, whatever keyword it declares, and nothing in its line shows that.
        if (kind == AnalysisKind.Uses)
            notChecked = NotCheckedKeywords(host, results, include_compiler_generated);

        // The header names the member asked about in full where another member of its name would
        // read alike, since it is all that shows which member the answer is about, and where a
        // short name in its line would stand for two classes.
        var display = symbol is IMember asked
            ? ReferenceFormatter.NameAmong(asked, namesakes(asked), (m, full) => ReferenceFormatter.FormatSymbol(m, full))
            : ReferenceFormatter.FormatSymbol(symbol);
        // Code sets a property without a setter only through its backing field, which no interface
        // member it implements and no declaration it overrides reaches.
        IReadOnlyList<string> reachedThrough = AnalysisDispatch.AsksWhoUses(kind) && symbol is IMember member
            && !(kind == AnalysisKind.AssignedBy && symbol is IProperty { Setter: null })
            ? UsageRoutes.For(host, member, listsCalls: false)
            : [];

        // Anything marked with the type shows it to be an attribute, so only an answer with
        // no result at all, before the generated ones are left out, is in doubt.
        if (uncheckedBase is not null && results.Count == 0)
            notChecked =
                $"Not checked: whether {display} is an attribute; its base class {uncheckedBase.TypeName} " +
                $"was not read, since {uncheckedBase.Reason}";

        // uses reads the code of the method's own parts, and of each accessor's for a property,
        // and names those whose code breaks off, since it read nothing past the break.
        IEnumerable<ISymbol> read = route is null ? [symbol] : route.Steps.Select(step => step.Symbol);
        var bodiesNotRead = kind == AnalysisKind.Uses
            ? host.NotCheckedBrokenBodies(read.OfType<IMethod>().SelectMany(host.BodiesReadForUses))
            : null;

        var subject = $"{display}{originSuffix}{viaSuffix}";
        return (bindings is not null ? FormatBindings(kind, subject, bindings, include_compiler_generated, limit)
                : listed is not null ? FormatAnswer(kind, subject, listed, include_compiler_generated, limit)
                : FormatAnswer(kind, subject, results, include_compiler_generated, limit)) +
            string.Concat(reachedThrough.Select(line => "\n" + line)) +
            (notChecked is null ? "" : "\n" + notChecked) +
            (bodiesNotRead is null ? "" : "\n" + bodiesNotRead);
    }

    /// <summary>
    /// The answer to <paramref name="kind"/> about <paramref name="subject"/>: a header counting
    /// the results in the kind's own words ("12 users of X.Y():"), then one result per line,
    /// sorted. Results that print alike are one line, and the count is of lines; results that
    /// would print alike and are different members are written in full, and so is a result in
    /// whose line a short name would stand for two classes
    /// (<see cref="ReferenceFormatter.NamesFor"/>). What the
    /// compiler generated is left out unless <paramref name="includeCompilerGenerated"/>, and
    /// an answer left empty by that alone has the line from <see cref="GeneratedNotShown"/>
    /// under its header.
    /// </summary>
    private static string FormatAnswer(AnalysisKind kind, string subject, IReadOnlyList<ISymbol> results,
        bool includeCompilerGenerated, int limit) =>
        FormatAnswer(kind, subject, results.Select(result => new Listed(result)).ToList(), includeCompilerGenerated, limit);

    /// <summary>
    /// <see cref="FormatAnswer(AnalysisKind, string, IReadOnlyList{ISymbol}, bool, int)"/> for
    /// results that can be uncertain: a member not known to read, or to write, a field ends with
    /// what received the field's address, as in
    /// "UI.Panel.Draw(int) (may write: calls UnityEngine.Rect.get_width() on it)", and one found
    /// so by both the question who reads and the question who writes, with "may read or write".
    /// A member several results report under is known to when any of them is.
    /// </summary>
    private static string FormatAnswer(AnalysisKind kind, string subject, IReadOnlyList<Listed> results,
        bool includeCompilerGenerated, int limit)
    {
        var lines = Lines(includeCompilerGenerated);
        return ListOutput.Format(lines, limit, AnalysisDispatch.CountedAs(kind), AnalysisDispatch.About(kind, subject),
            lines.Count == 0 ? GeneratedNotShown(Lines(withGenerated: true).Count) : null);

        List<string> Lines(bool withGenerated) =>
            Members(results, withGenerated)
                .Select(member => member.Uncertainty is { } uncertainty
                    ? $"{member.Line} (may {Verb(member.Results)}: {uncertainty})"
                    : member.Line)
                .ToList();

        // Only a member every result of which is uncertain is asked, so each says how.
        static string Verb(IEnumerable<Listed> uncertain) =>
            uncertain.Select(result => result.Access).Distinct().ToList() switch
            {
                [FieldAccessScanner.AccessKind.Read] => "read",
                [FieldAccessScanner.AccessKind.Write] => "write",
                _ => "read or write",
            };
    }

    /// <summary>
    /// The members an answer lists, sorted by their lines: each the results that print alike,
    /// with the uncertainty they share (<see cref="FieldAccessScanner.Uncertainty.Merge"/>), null
    /// where one of them is certain. What the compiler generated is left out unless
    /// <paramref name="withGenerated"/>.
    /// </summary>
    private static List<(string Line, FieldAccessScanner.Uncertainty Uncertainty, IReadOnlyList<Listed> Results)> Members(
        IReadOnlyList<Listed> results, bool withGenerated)
    {
        var shown = results.Where(result => withGenerated || !IsCompilerGenerated(result.Symbol)).ToList();
        var name = ReferenceFormatter.NamesFor(shown.Select(result => result.Symbol));
        return shown
            .GroupBy(result => name(result.Symbol))
            .OrderBy(member => member.Key, StringComparer.Ordinal)
            .Select(member => (member.Key, FieldAccessScanner.Uncertainty.Merge(member.Select(result => result.Uncertainty)),
                (IReadOnlyList<Listed>)member.ToList()))
            .ToList();
    }

    /// <summary>
    /// A result of a question with what keeps it from being certain: for a method that only takes
    /// the address of a field asked about, what received it (<see cref="FieldAccessScanner.Uncertainty"/>),
    /// with <paramref name="Access"/> saying whether the question was who reads or who writes;
    /// null for a certain result.
    /// </summary>
    private readonly record struct Listed(ISymbol Symbol, FieldAccessScanner.Uncertainty Uncertainty = null,
        FieldAccessScanner.AccessKind Access = FieldAccessScanner.AccessKind.Read);

    /// <summary>
    /// The methods that read, or write, a field, as an answer lists them: code the compiler
    /// generated under the member it was written in, each with what keeps it uncertain.
    /// </summary>
    private static IReadOnlyList<Listed> Listings(AssemblyHost host, IReadOnlyList<FieldAccessScanner.Access> accesses,
        FieldAccessScanner.AccessKind access) =>
        host.AttributeToSource(accesses.Select(found => found.Symbol).ToList())
            .Zip(accesses, (source, found) => new Listed(source, found.Uncertainty, access))
            .ToList();

    /// <summary>How many of the classes that bind a member its line names before it counts the rest.</summary>
    private const int BindersNamed = 3;

    /// <summary>
    /// <see cref="FormatAnswer(AnalysisKind, string, IReadOnlyList{ISymbol}, bool, int)"/> for the
    /// two interface questions. A member that only classes below its own bind ends with those
    /// classes, as in
    /// "Shop.Counter.Open() (for Shop.Kiosk, Shop.Stall, Shop.Stand and 2 more)": it
    /// implements the interface member for their objects alone, and without them the line
    /// would read as if its own class had the interface. A member several results print
    /// alike for is one line, without classes when one of them is bound by its own class.
    /// </summary>
    private static string FormatBindings(AnalysisKind kind, string subject,
        IReadOnlyList<InterfaceImplementations.Found> bindings, bool includeCompilerGenerated, int limit)
    {
        var lines = Lines(includeCompilerGenerated);
        return ListOutput.Format(lines, limit, AnalysisDispatch.CountedAs(kind), AnalysisDispatch.About(kind, subject),
            lines.Count == 0 ? GeneratedNotShown(Lines(withGenerated: true).Count) : null);

        List<string> Lines(bool withGenerated)
        {
            var shown = bindings.Where(found => withGenerated || !IsCompilerGenerated(found.Member)).ToList();
            var name = ReferenceFormatter.NamesFor(shown.Select(found => found.Member));
            return shown
                .GroupBy(found => name(found.Member))
                .OrderBy(member => member.Key, StringComparer.Ordinal)
                .Select(member => member.Key + BoundBy(member))
                .ToList();
        }

        static string BoundBy(IEnumerable<InterfaceImplementations.Found> member)
        {
            if (member.Any(found => found.BoundBy.Count == 0))
                return "";
            var binders = member.SelectMany(found => found.BoundBy)
                .Select(ReferenceFormatter.FormatTypeName)
                .Distinct()
                .Order(StringComparer.Ordinal)
                .ToList();
            var more = binders.Count - BindersNamed;
            return $" (for {string.Join(", ", binders.Take(BindersNamed))}{(more > 0 ? $" and {more} more" : "")})";
        }
    }

    /// <summary>
    /// The line under the header of an empty answer when the call with
    /// include_compiler_generated lists <paramref name="generated"/> lines, or null when it
    /// lists none either. Without it "No implementations" reads as "there is none" where an
    /// async method's state machine is one. An answer with results gets no such line: what it leaves out are mostly the fields
    /// and helper methods of closure and state machine classes whose source member it lists,
    /// and the line would stand under about every fifth answer to who uses a type (measured
    /// 2026-10-11 on 2,418 types of five assemblies).
    /// </summary>
    private static string GeneratedNotShown(int generated) =>
        ListOutput.NotShown(new LeftOut(inaccessible: 0, generated, generatedNeedAll: false),
            AccessibilityFilter.All, empty: true);

    /// <summary>
    /// The methods that read or write a field, as <see cref="Listings"/> lists them for an
    /// answer to <paramref name="kind"/>.
    /// </summary>
    private static IReadOnlyList<Listed> AccessListings(AssemblyHost host, AnalysisKind kind,
        IReadOnlyList<FieldAccessScanner.Access> accesses) =>
        Listings(host, accesses,
            kind == AnalysisKind.ReadBy ? FieldAccessScanner.AccessKind.Read : FieldAccessScanner.AccessKind.Write);

    /// <summary>Whether a kind asks who reads or who writes, or null for any other kind.</summary>
    private static FieldAccessScanner.AccessKind? AccessKindOf(AnalysisKind kind) => kind switch
    {
        AnalysisKind.ReadBy => FieldAccessScanner.AccessKind.Read,
        AnalysisKind.AssignedBy => FieldAccessScanner.AccessKind.Write,
        _ => null,
    };

    /// <summary>
    /// True for a symbol the compiler generated, by the rules of <see cref="CompilerGeneratedFilter"/>.
    /// A type only referenced from another assembly cannot be told and counts as written in source.
    /// What only the compiler's code in an async method uses counts as generated, whatever the
    /// symbol is.
    /// </summary>
    private static bool IsCompilerGenerated(ISymbol symbol) => symbol switch
    {
        IMember member => CompilerGeneratedFilter.IsCompilerGenerated(member),
        ITypeDefinition type => CompilerGeneratedFilter.IsCompilerGenerated(type),
        MethodUseScanner.CompilerUse => true,
        _ => false,
    };

    /// <summary>
    /// The empty answer to <paramref name="kind"/> about <paramref name="subject"/> ("No users
    /// of X.Y()"), followed by <paramref name="reason"/>, which says why nothing was found.
    /// </summary>
    private static string FormatEmptyAnswer(AnalysisKind kind, string subject, string reason) =>
        ListOutput.Header(0, AnalysisDispatch.CountedAs(kind), AnalysisDispatch.About(kind, subject)) + "\n" + reason;

    /// <summary>
    /// A usage question about a property or event, restated as questions ILSpyX can answer:
    /// the underlying symbols to analyze and how they are named back to the caller.
    /// </summary>
    private sealed record SyntheticRoute(
        ISymbol Subject,
        IReadOnlyList<(ISymbol Symbol, AnalysisKind Kind)> Steps,
        IReadOnlyList<string> Via)
    {
        /// <summary>
        /// Run every step and merge. Each analyzer sorts its own output, but concatenating
        /// sorted lists is not itself sorted, so the merged list is re-sorted for a stable,
        /// readable order. A method that touches the member two ways — reading and writing a
        /// property, subscribing and raising an event — comes back once per step;
        /// <see cref="FormatAnswer(AnalysisKind, string, IReadOnlyList{Listed}, bool, int)"/> collapses the
        /// duplicate lines.
        ///
        /// The member being analyzed is dropped from its own results. ILSpyX reports a use
        /// that sits inside an accessor as a use by the property or event that accessor
        /// belongs to, so every field-like event lists itself — its add and remove accessors
        /// touch the subscriber list by construction. That is an artifact of asking the
        /// question about the accessors, not a call site anyone can act on, and it reads as
        /// if the event used itself. The outgoing direction needs the same filter for the
        /// mirror-image reason: a getter that calls its own setter would otherwise make the
        /// property appear in the list of what it uses. A reference to or from a
        /// <em>different</em> member of the same type reports under that member's name and is
        /// unaffected. The member is recognized by its definition, see
        /// <see cref="DefinitionOf"/>.
        ///
        /// What carries an attribute that sets the property by name is not such an artifact
        /// and stays, the property itself included when it carries one.
        /// <paramref name="undecided"/> is what carries an attribute whose bytes did not decide
        /// whether it sets the property.
        ///
        /// A step on the field keeps what makes a method's access uncertain, a method that only
        /// passes the field's address on to code no body in the assembly shows, so that the
        /// answer marks it as the field's own answer does; a step on an accessor, answered by who
        /// calls it, is certain.
        /// </summary>
        public IReadOnlyList<Listed> Run(AssemblyHost host, out IReadOnlyList<AttributeCarriers.Undecided> undecided)
        {
            var self = Steps
                .Select(step => DefinitionOf(step.Symbol))
                .Append(DefinitionOf(Subject))
                .ToHashSet();

            var open = new List<AttributeCarriers.Undecided>();
            var results = Steps
                .SelectMany(step =>
                {
                    if (step.Symbol is IField field && AccessKindOf(step.Kind) is { } access)
                        return Listings(host, host.FindFieldAccesses(field, access), access)
                            .Where(result => !IsSelf(result.Symbol));
                    var (inCode, asAttribute) = AskApart(host, step.Kind, step.Symbol, out var ofStep);
                    open.AddRange(ofStep);
                    return inCode
                        .Where(result => !IsSelf(result))
                        .Concat(asAttribute)
                        .Select(result => new Listed(result));
                })
                .OrderBy(result => ReferenceFormatter.FormatSymbol(result.Symbol), StringComparer.Ordinal)
                .ToList();
            undecided = open;
            return results;

            bool IsSelf(ISymbol result) => DefinitionOf(result) is { } definition && self.Contains(definition);
        }

        /// <summary>
        /// The definition a symbol stands for, as its file's path and its row, or null for one
        /// without a row. The printed name does not serve: inside a generic class the code names
        /// the class's own member on the constructed type, <c>Box&lt;T&gt;.set_Value(T)</c>,
        /// which prints unlike the definition, <c>Box&lt;&gt;.set_Value(T)</c>. A member of
        /// another assembly can have the same row number, so the file belongs to the comparison,
        /// by its path, since the host's type system and the decompiler's, in which
        /// <c>uses</c> scans, read the assembly through objects of their own.
        /// </summary>
        private static (string File, EntityHandle Row)? DefinitionOf(ISymbol symbol) =>
            symbol is IEntity { MetadataToken.IsNil: false, ParentModule.MetadataFile: { } file } entity
                ? (file.FileName, entity.MetadataToken)
                : null;
    }

    /// <summary>
    /// The answer to <paramref name="kind"/> about <paramref name="symbol"/>: the ILSpyX
    /// analyzer's, or for who uses a type, <see cref="TypeUsageScanner"/>'s, since the analyzer
    /// for that question fails on an attribute the metadata library's decoder cannot read, or
    /// for what a method uses,
    /// <see cref="MethodUseScanner"/>'s, since the analyzer for that question resolves what a
    /// body names without the method's type parameters, or for who uses a method,
    /// <see cref="AssemblyHost.FindMethodUsers"/>'s, since the analyzers for that question
    /// count the users of a member the method hides, or for a type's extension methods,
    /// <see cref="AssemblyHost.FindExtensionMethods"/>'s, since the analyzer for that question
    /// looks in static classes alone and passes over a receiver passed by reference. Who uses
    /// a constructor is that answer and what carries an attribute applied through that
    /// constructor, and who uses a property's setter is that answer and what carries an
    /// attribute that sets the property by name: uses no method body shows. Where an attribute is
    /// applied to the assembly or to the module, which the analyzer answers alike with the
    /// module, the answer names the <see cref="GlobalAttributeTarget"/> that carries it. An
    /// attribute the compiler stores outside the attribute rows is read by
    /// <see cref="CompilerStoredAttributes"/>, which takes the analyzer's place for those kept as
    /// flags. For a kind that asks who uses the symbol, each use found in compiler-generated code is
    /// reported under the member it was written in, before a route filters out the member
    /// itself, so a use inside a lambda in the member's own accessor is still recognized as
    /// the member using itself. <paramref name="undecided"/> is what carries an attribute whose
    /// bytes did not decide whether it names the type asked about, or sets the property whose
    /// setter is asked about.
    /// </summary>
    private static IReadOnlyList<ISymbol> Ask(AssemblyHost host, AnalysisKind kind, ISymbol symbol,
        out IReadOnlyList<AttributeCarriers.Undecided> undecided)
    {
        var (inCode, asAttribute) = AskApart(host, kind, symbol, out undecided);
        return [.. inCode, .. asAttribute];
    }

    /// <summary>
    /// <see cref="Ask"/> with the uses only an attribute shows, of a constructor or of a
    /// setter, apart from the others.
    /// </summary>
    private static (IReadOnlyList<ISymbol> InCode, IReadOnlyList<ISymbol> AsAttribute) AskApart(
        AssemblyHost host, AnalysisKind kind, ISymbol symbol, out IReadOnlyList<AttributeCarriers.Undecided> undecided)
    {
        undecided = [];
        var type = symbol as ITypeDefinition;
        IReadOnlyList<ISymbol> results;
        if (type is not null && kind == AnalysisKind.UsedBy)
            (results, undecided) = host.FindTypeUsers(type);
        else if (kind == AnalysisKind.Uses)
            results = host.FindUsedSymbols((IMethod)symbol);
        else if (kind == AnalysisKind.UsedBy && symbol is IMethod asked)
            results = host.FindMethodUsers(asked);
        else if (type is not null && kind == AnalysisKind.ExtensionMethods)
            results = host.FindExtensionMethods(type);
        else if (type is not null && kind == AnalysisKind.AppliedTo && CompilerStoredAttributes.IsOnMembers(type.FullTypeName))
            results = [];
        else
            results = host.RunAnalyzer(AnalysisDispatch.HeaderFor(kind), symbol, AnalysisDispatch.AnalyzerFor(kind));

        // Applying an attribute uses one of its constructors, and setting a property by name
        // in one uses the property's setter. No method body shows either.
        IReadOnlyList<ISymbol> asAttribute = [];
        if (kind == AnalysisKind.UsedBy && symbol is IMethod { IsStatic: false } method)
        {
            if (method.IsConstructor)
                asAttribute = host.FindAttributeCarriers(method);
            else if (method is { AccessorKind: System.Reflection.MethodSemanticsAttributes.Setter, AccessorOwner: IProperty property })
                (asAttribute, undecided) = host.FindNamedArgumentCarriers(property);
        }

        if (type is not null && kind == AnalysisKind.AppliedTo)
            results = [.. results.Where(result => result is not IModule), .. host.FindGlobalAttributeTargets(type),
                .. host.FindStoredAttributes(type.FullTypeName.Equals).Carriers.Select(stored => stored.Carrier)];
        return AnalysisDispatch.AsksWhoUses(kind)
            ? (host.AttributeToSource(results), host.AttributeToSource(asAttribute))
            : (results, asAttribute);
    }

    /// <summary>What an attribute left undecided about a type, and about a field or property.</summary>
    private const string NamesIt = "names it", SetsIt = "sets it";

    /// <summary>
    /// The lines an answer ends with for the attributes whose bytes did not decide whether
    /// they name the type asked about, or set the member asked about, which
    /// <paramref name="unknown"/> says (see <see cref="AttributeArgumentReader"/>): one line
    /// for each attribute class and enum, or null when there is none.
    /// <paramref name="results"/> gives what the answer lists, as it names them; a carrier it
    /// lists for another use gets no line.
    /// </summary>
    private static string NotCheckedAttributes(AssemblyHost host,
        IReadOnlyList<AttributeCarriers.Undecided> undecided, Func<IReadOnlyList<ISymbol>> results, string unknown)
    {
        if (undecided.Count == 0)
            return null;
        // A carrier is told from a listed member by its full name, which tells apart two members
        // whose short names read alike.
        var listed = results().Select(result => ReferenceFormatter.FormatSymbol(result, full: true)).ToHashSet(StringComparer.Ordinal);
        var lines = undecided
            .Select(attributes => (attributes.Attribute, attributes.Enum, Carriers: Unlisted(host.AttributeToSource(attributes.Carriers))))
            .Where(attributes => attributes.Carriers.Count > 0)
            .Select(attributes =>
                $"Not checked: whether {attributes.Attribute} on {string.Join(", ", attributes.Carriers)} {unknown}; " +
                $"its bytes fit more than one size of {attributes.Enum}")
            .ToList();
        return lines.Count == 0 ? null : string.Join("\n", lines);

        List<string> Unlisted(IReadOnlyList<ISymbol> carriers)
        {
            var unlisted = carriers.Where(carrier => !listed.Contains(ReferenceFormatter.FormatSymbol(carrier, full: true))).ToList();
            var name = ReferenceFormatter.NamesFor(unlisted);
            return unlisted.Select(name).Distinct().Order(StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>
    /// The methods the marks of an answer's lines name, as the decompiler's type system read them
    /// (<see cref="FieldAccessScanner.Uncertainty.Named"/>): those of the members
    /// <see cref="Members"/> makes of the answer's listings, which put code the compiler
    /// generated under the member it was written in, so that the line on keywords stands for the
    /// marks of the members the answer lists and for no other.
    /// </summary>
    private static IReadOnlyList<ISymbol> MarkedMethods(IReadOnlyList<Listed> listed, bool includeCompilerGenerated) =>
        Members(listed, includeCompilerGenerated)
            .SelectMany(member => member.Uncertainty?.Named ?? [])
            .Distinct()
            .Cast<ISymbol>()
            .ToList();

    /// <summary>
    /// The lines an answer ends with for the methods it names whose parameters are written
    /// <c>ref</c> for want of a keyword (<see cref="UnknownKeywords"/>), or null when it names
    /// none. The methods are those an answer to what a method uses lists, or the method of another
    /// assembly's type that an answer's header names.
    /// </summary>
    private static string NotCheckedKeywords(AssemblyHost host, IReadOnlyList<ISymbol> results,
        bool includeCompilerGenerated) =>
        UnknownKeywords.Lines(host, results
                .Where(result => includeCompilerGenerated || !IsCompilerGenerated(result))
                .Select(result => result is MethodUseScanner.CompilerUse use ? use.Symbol : result)
                .OfType<IMethod>(),
            on => $"whether ref on a method of {on} is out, in or ref readonly");

    /// <summary>
    /// How a usage question about a property or event is answered, or <c>null</c> when an
    /// ILSpyX analyzer answers the (symbol, kind) pair directly.
    /// </summary>
    /// <remarks>
    /// These questions are answered for methods, types, and fields only — who uses a method by
    /// <see cref="AssemblyHost.FindMethodUsers"/>, who uses a type
    /// by <see cref="TypeUsageScanner"/>, what a method uses by <see cref="MethodUseScanner"/>,
    /// and who reads or writes a field by
    /// <see cref="FieldAccessScanner"/>. A property or event therefore has a native route in neither
    /// direction: not to the call sites that reference it — the question most often asked of
    /// it, since in decompiled code most of the interesting surface is properties rather than
    /// fields — and not to what its own code calls either.
    ///
    /// Both directions are answered through the accessors, which is where the bodies live and
    /// what call sites actually reference, plus for a field-like event the field holding its
    /// subscriber list, and for the incoming kinds on a property whose accessors a compiler wrote
    /// the field holding its value, which code outside the accessors reads and writes where C#
    /// writes the property: in a constructor that sets a get-only one and in an initializer, where
    /// VB code names the field, and wherever F# source names a <c>member val</c>, a record's or a
    /// union case's field or a module value
    /// (<see cref="CompilerGeneratedFilter.BackingFieldOf(IProperty)"/>). For C# and VB, and for a
    /// union case's field named <c>_x</c>, that is the same substitution a decompiler makes when it
    /// presents a property or an event; it writes F#'s other fields by their names (read in
    /// <see cref="CompilerGeneratedFilter.IsBackingFieldOf(IField, IProperty)"/>).
    /// <c>OverriddenBy</c> and <c>ImplementedBy</c> are left alone:
    /// <see cref="AssemblyHost.FindOverrides"/> answers the first for a property or an event
    /// as it stands, and <see cref="AssemblyHost.FindImplementations"/> the second.
    /// </remarks>
    private static SyntheticRoute RouteFor(ISymbol symbol, AnalysisKind kind)
    {
        if (symbol is IProperty property)
        {
            // The accessors' own reads and writes of the backing field come back as the
            // property, which SyntheticRoute.Run drops from its own results.
            var backingField = CompilerGeneratedFilter.BackingFieldOf(property);
            return kind switch
            {
                // Who reads a write-only property stays the error, also where a backing field
                // remains beside the setter, as in a library that holds a setter and its field
                // without a getter, or where the setter alone writes the field keyword: outside
                // the accessors only VB code can read such a field, by its name, and used_by, to
                // which the error points, lists it.
                AnalysisKind.ReadBy => WithField(property, AnalysisKind.UsedBy,
                    RequireAccessor(property.Getter, answeredByField: false, property, kind, "getter", "write-only"),
                    backingField, [AnalysisKind.ReadBy], BackingFieldVia),
                AnalysisKind.AssignedBy => WithField(property, AnalysisKind.UsedBy,
                    RequireAccessor(property.Setter, answeredByField: backingField is not null, property, kind,
                        "setter", "read-only"),
                    backingField, [AnalysisKind.AssignedBy], BackingFieldVia),
                // UsedBy and Uses reach the accessors unchanged, unlike the pair above, which are
                // read and assign questions an accessor can only answer as "who calls me?".
                AnalysisKind.UsedBy => WithField(property, kind,
                    DeclaredAccessors(property, property.Getter, property.Setter),
                    backingField, [AnalysisKind.ReadBy, AnalysisKind.AssignedBy], BackingFieldVia),
                // Uses is the one outgoing direction: "what does this property call?" is
                // "what do its accessors call?". An abstract or interface accessor has no
                // body to read and contributes nothing, which is the honest answer for one.
                AnalysisKind.Uses => Route(property, kind,
                    DeclaredAccessors(property, property.Getter, property.Setter)),
                _ => null,
            };
        }

        // An event has no read/assign split — subscribing, unsubscribing, and raising are all
        // "use", so UsedBy unions them and no other kind needs rerouting. Raising reads the
        // subscriber list directly, so omitting the backing field would answer "who uses this
        // event?" with the subscribers alone and leave every raise site out.
        //
        // Uses is deliberately not offered here. A field-like event's accessors are generated,
        // so the answer would be the compiler's own subscriber-list bookkeeping — noise, not a
        // fact about the code anyone wrote.
        if (symbol is IEvent evt && kind == AnalysisKind.UsedBy)
            return WithField(evt, AnalysisKind.UsedBy,
                DeclaredAccessors(evt, evt.AddAccessor, evt.RemoveAccessor, evt.InvokeAccessor),
                CompilerGeneratedFilter.BackingFieldOf(evt), [AnalysisKind.ReadBy, AnalysisKind.AssignedBy],
                "the subscriber list");

        return null;
    }

    /// <summary>How the header names a property's backing field among what was consulted.</summary>
    private const string BackingFieldVia = "the backing field";

    /// <summary>
    /// A route that asks one question of each accessor and nothing else. The question is not
    /// always the kind the caller asked for — <c>ReadBy</c> and <c>AssignedBy</c> arrive here
    /// as <c>UsedBy</c>, because what an accessor can answer is who calls it.
    /// </summary>
    private static SyntheticRoute Route(
        ISymbol subject, AnalysisKind question, IReadOnlyList<IMethod> accessors) =>
        new(subject,
            [.. accessors.Select(a => ((ISymbol)a, question))],
            [.. accessors.Select(a => a.Name)]);

    /// <summary>
    /// <see cref="Route"/>, and where the member keeps what it holds in a field the compiler
    /// added, <paramref name="field"/>, each of <paramref name="fieldQuestions"/> asked of that
    /// field, which the header names as <paramref name="fieldVia"/>.
    /// </summary>
    private static SyntheticRoute WithField(ISymbol subject, AnalysisKind question, IReadOnlyList<IMethod> accessors,
        IField field, IReadOnlyList<AnalysisKind> fieldQuestions, string fieldVia) =>
        field is null
            ? Route(subject, question, accessors)
            : new SyntheticRoute(subject,
                [.. accessors.Select(a => ((ISymbol)a, question)), .. fieldQuestions.Select(q => ((ISymbol)field, q))],
                [.. accessors.Select(a => a.Name), fieldVia]);

    /// <summary>
    /// The accessor a read or assign question resolves to, none where the property's backing
    /// field answers it alone (<paramref name="answeredByField"/>), as it does who sets a
    /// get-only auto-property, or an error naming why the property cannot answer it. A read-only
    /// property without such a field is never assigned and a write-only one is never read, so
    /// an empty answer would be true but unreadable — indistinguishable from a property that
    /// simply has no call sites, which is the opposite conclusion.
    /// </summary>
    private static IReadOnlyList<IMethod> RequireAccessor(IMethod accessor, bool answeredByField, IProperty property,
        AnalysisKind kind, string role, string shape) =>
        accessor is not null ? [accessor]
        : answeredByField ? []
        : throw new ArgumentException(
            $"Analysis kind '{kind.ToSchemaName()}' on a property resolves to its {role}, and " +
            $"{ReferenceFormatter.FormatSymbol(property)} is {shape}. " +
            "Use kind 'used_by' for every call site of the property.");

    /// <summary>
    /// The error for a read or assign question about a constant, a decimal constant included.
    /// The compiler copies a constant's value into each place that uses it, so no instruction
    /// names the constant, and an empty answer would read as proof that nothing uses it. An
    /// enum value points to who uses its enum, the nearest question the compiled code answers:
    /// the methods that work with the enum through a variable, parameter or member of its type,
    /// whichever of its values they use.
    /// </summary>
    /// <param name="declaredIn">
    /// The assembly the constant was read from, when it is not the one inspected.
    /// </param>
    private static ArgumentException ConstantError(AnalysisKind kind, IField constant, string declaredIn)
    {
        var name = ReferenceFormatter.FormatSymbol(constant);
        var where = declaredIn is null ? "" : $" in {declaredIn}";
        var message = kind == AnalysisKind.AssignedBy
            ? $"{name} is a constant{where}: only its declaration sets it, and the compiler copies its " +
              "value into each place that uses it."
            : $"{name} is a constant{where}: the compiler copies its value into each place that uses it, " +
              "so the compiled code does not show which code reads it.";
        if (constant.DeclaringTypeDefinition is { Kind: TypeKind.Enum } enumType)
            message += $" Kind '{AnalysisKind.UsedBy.ToSchemaName()}' on {ReferenceFormatter.FormatTypeName(enumType)} " +
                "lists the methods that work with that enum through a variable, parameter or member of its type.";
        return new ArgumentException(message);
    }

    /// <summary>
    /// The accessors that exist among <paramref name="candidates"/>. An empty result means
    /// malformed metadata — a C# property declares at least one accessor and a C# event
    /// declares add and remove — so it is reported rather than passed off as "used nowhere".
    /// </summary>
    private static IReadOnlyList<IMethod> DeclaredAccessors(
        IMember member, params IMethod[] candidates)
    {
        var present = candidates.Where(a => a != null).ToList();
        if (present.Count == 0)
            throw new ArgumentException(
                $"{ReferenceFormatter.FormatSymbol(member)} declares no accessors, " +
                "so it has no call sites to analyze.");
        return present;
    }

    /// <summary>
    /// Why a question about a type nothing in the assembly names finds nothing: not in a
    /// reference row, a signature, a method body or an attribute. Saying so below the empty
    /// answer keeps a misspelled name from reading as an unused type.
    /// </summary>
    private const string NotReferenced =
        "This assembly neither defines nor references a type of that name.";

    /// <summary>
    /// The line an answer about a type nothing in the assembly names ends with: the assembly it
    /// forwards the type to, which keeps the empty answer from reading as a type that is not
    /// there at all, or else <see cref="NotReferenced"/>, followed by the types the caller may
    /// have meant, where any lies in another namespace or class
    /// (<see cref="SymbolResolver.Meant(string, string)"/>). <paramref name="subject"/> names the
    /// type in the line, as "it" under an answer about the type itself.
    /// </summary>
    private static string NotNamedHere(SymbolResolver resolver, SymbolResolver.ExternalTypeName type, string subject) =>
        type.Forward is { } target
            ? $"This assembly forwards {subject} to {target}."
            : resolver.Meant(type.Display) is { } meant
                ? $"{NotReferenced} Types {meant}."
                : NotReferenced;

    /// <summary>
    /// The line an answer about a member nothing references ends with when no assembly ILens
    /// found defines the type. A constant leaves no reference either, so without the assembly
    /// that declares it, the empty answer does not show that nothing uses the member. Where the
    /// assembly names the type (<paramref name="namesType"/>), its code can also call a member of
    /// a base type or an interface in the member's place, which that assembly alone would show.
    /// </summary>
    private static string ConstantNotRuledOut(SymbolResolver.ExternalTypeName type, string member_name, bool namesType) =>
        $"ILens cannot tell whether {member_name} is a constant, whose value the compiler copies into each " +
        $"use{(namesType ? ", or whether code reaches it through a base type or an interface" : "")}: " +
        $"no assembly it found defines {type.Display}" +
        (type.Origin is null ? "." : $", which comes from {type.Origin}.");

    /// <summary>
    /// The line ImplementedBy adds for a type from another assembly: the assembly's metadata
    /// does not show which interfaces another assembly's classes implement.
    /// </summary>
    private const string ImplementedThroughOtherAssemblies =
        "Types deriving from a class in another assembly may also implement it through that class; " +
        "this assembly does not show which.";

    /// <summary>
    /// <see cref="Analyze"/> for a type the assembly does not define, answered from the
    /// assembly's own references to it by <see cref="TypeUsageScanner"/>. A question those
    /// references cannot answer is an error saying why. <paramref name="through"/> is the type the
    /// caller asked about where <paramref name="type"/> is the base type that declares its member.
    /// </summary>
    private static string AnalyzeExternal(AssemblyHost host, SymbolResolver.ExternalTypeName type,
        AnalysisKind kind, string member_name, SymbolResolver.MethodHint hint, string parameter_name,
        bool non_default_only, bool include_compiler_generated, int limit,
        SymbolResolver.ExternalTypeName through = null)
    {
        if (string.IsNullOrEmpty(member_name))
        {
            ValidateKind(kind, SymbolCategory.Type);
            var (found, unknown, undecided) = host.ScanReferences(type, scan =>
            {
                var results = kind switch
                {
                    AnalysisKind.UsedBy => scan.UsedBy(),
                    AnalysisKind.InstantiatedBy => scan.InstantiatedBy(),
                    AnalysisKind.ExposedBy => scan.ExposedBy(),
                    AnalysisKind.ExtensionMethods => scan.ExtensionMethods(host.Resolver.ExtensionMethods),
                    AnalysisKind.AppliedTo => scan.AppliedTo(),
                    AnalysisKind.ImplementedBy => scan.ImplementedBy(),
                    _ => throw new InvalidOperationException($"No type-level scan for analysis kind '{kind}'."),
                };
                // An attribute that may name the type keeps an empty answer from saying that
                // nothing in the assembly names it.
                var mayNameIt = kind == AnalysisKind.UsedBy ? scan.UndecidedUses : [];
                return (results, results.Count == 0 && mayNameIt.Count == 0 && !IsNamedAnywhere(scan, kind), mayNameIt);
            });
            var caveat = kind == AnalysisKind.ImplementedBy ? "\n" + ImplementedThroughOtherAssemblies : "";
            var notChecked = NotCheckedAttributes(host, undecided, () => host.AttributeToSource(found), NamesIt);
            return (unknown
                ? FormatEmptyAnswer(kind, type.Display, NotNamedHere(host.Resolver, type, "it"))
                : FormatExternalAnswer(host, kind, type.Display, found, include_compiler_generated, limit)) + caveat +
                (notChecked is null ? "" : "\n" + notChecked);
        }

        SymbolResolver.ValidateDisambiguationArgs(hint);
        // Checked before the member is looked up: a member nothing references gets an empty
        // answer, which would otherwise pass for an answer to a question no member can take.
        if (AnalysisDispatch.AppliesTo(kind).All(category => category == SymbolCategory.Type))
            throw new ArgumentException(
                $"Analysis kind '{kind.ToSchemaName()}' is valid only for a type; omit {nameof(member_name)} to analyze {type.Display} itself.");
        if (kind is AnalysisKind.Uses or AnalysisKind.Implements)
            throw new ArgumentException(
                $"Analysis kind '{kind.ToSchemaName()}' " +
                (kind == AnalysisKind.Uses ? "reads the member's body" : "needs the class that declares the member") +
                $", which is in the assembly that defines {type.Display}, not in this one. Analyze that assembly instead.");
        if (kind == AnalysisKind.CallSites)
            return ExternalCallSites(host, type, member_name, hint, parameter_name, non_default_only, limit);
        if (kind is AnalysisKind.OverriddenBy or AnalysisKind.ImplementedBy)
            throw new ArgumentException(
                $"Analysis kind '{kind.ToSchemaName()}' is not available on a member of {type.Display}, which this " +
                "assembly does not define: an override or implementation here leaves no reference to " +
                "the member it overrides or implements.");

        // Only a kind a method can take is answered by an extension method.
        var extensions = AnalysisDispatch.AppliesTo(kind).Contains(SymbolCategory.Method)
            ? host.Resolver.ExtensionsNamed(type, member_name, hint)
            : [];
        // The member found, whose routes the answer names.
        ReferencedMemberGroup group = null;
        var (display, answer, fieldAnswer, missing, undecidedSets, notInherited, named, namesType, notFitting) = host.ScanReferences<
            (string, IReadOnlyList<ISymbol>, IReadOnlyList<FieldAccessScanner.Access>, string,
            IReadOnlyList<AttributeCarriers.Undecided>, string, IMethod, bool, OverloadsNotFitting)>(type, scan =>
        {
            var members = scan.ReferencedMembers();
            var setByName = scan.MembersSetByName();
            var member = ResolveReferencedMember(members, setByName,
                type.Display, type.LookupNames[0].Name, member_name, hint, extensions);
            // An attribute sets a field or a property, the latter through its setter, so only a
            // question about who writes or uses one of them is about attributes.
            var asksWhoSets = kind is AnalysisKind.AssignedBy or AnalysisKind.UsedBy;
            if (member == null)
            {
                // Whether the assembly names the type anywhere, which the answer says where it does
                // not, except for the class of an attribute that no row would name.
                var namesType = members.Count > 0 || setByName.Count > 0 || scan.IsNamed;
                return ($"{type.Display}.{member_name}", null, null,
                    DescribeMissingMember(host.Resolver, namesType || scan.IsCompilerStored, members, setByName, type, member_name), [],
                    asksWhoSets ? NotCheckedInherited(scan, type, member_name, SetterPropertyOf(member_name)) : null,
                    null, namesType, null);
            }

            ValidateKind(kind, member.Category);
            if (member.NotFitting is not null)
                return (member.Display, null, null, null, [],
                    asksWhoSets ? NotCheckedInherited(scan, type, SetterPropertyOf(member_name)) : null,
                    null, true, member.NotFitting);
            group = member;
            IReadOnlyList<ISymbol> carriers = [];
            IReadOnlyList<AttributeCarriers.Undecided> open = [];
            if (asksWhoSets && member.SetByName is { } named)
                (carriers, open) = (scan.CarriersOf(named), scan.SetByName.UndecidedOn(named));
            var notRead = !asksWhoSets ? null : member.Category == SymbolCategory.Method
                ? NotCheckedInherited(scan, type, SetterPropertyOf(member_name))
                : NotCheckedInherited(scan, type, member_name);

            if (member.Category == SymbolCategory.Field)
                return (member.Display, null,
                    [.. scan.AccessesOf(member.Parts, AccessKindOf(kind).Value),
                     .. carriers.Select(carrier => new FieldAccessScanner.Access(carrier, null))],
                    null, open, notRead, null, true, null);
            // The header names the method as the record of calls reads its rows (CallRows), a
            // setter only attributes use by none.
            if (member.Category == SymbolCategory.Method)
                return (member.Display, [.. scan.CallersOf(member.Parts), .. scan.CarriersOf(member.Parts), .. carriers],
                    null, null, open, notRead, member.Parts.FirstOrDefault()?.Called, true, null);

            // A property or event is used through its accessors, as for a type the assembly
            // defines; only the accessors this assembly references can be asked about.
            var accessors = kind switch
            {
                AnalysisKind.ReadBy => member.Parts.Where(p => p.Name.StartsWith("get_", StringComparison.Ordinal)).ToList(),
                AnalysisKind.AssignedBy => member.Parts.Where(p => p.Name.StartsWith("set_", StringComparison.Ordinal)).ToList(),
                _ => member.Parts,
            };
            var via = accessors.Count == 0 ? "" : $" (via {string.Join(", ", accessors.Select(a => a.Name).Distinct())})";
            return (member.Display + via, [.. scan.CallersOf(accessors), .. carriers], null, null, open, notRead, null, true, null);
        });
        var trailing = notInherited is null ? "" : "\n" + notInherited;

        if (missing is not null || notFitting is not null)
        {
            // A member the type inherits is named in the code by the base type that declares it,
            // as C# compiles a use of it, so it is answered through that type, where the assembly
            // names the type asked about: where it does not, none of its code uses the type, as
            // the answer says.
            if (namesType && host.Resolver.DeclaringBaseThrough(type, member_name, hint) is { } declaring)
                return AnalyzeExternal(host, declaring, kind, member_name, hint, null, false, include_compiler_generated, limit,
                    through ?? type);
            if (notFitting is not null)
                return UnusedOverload(host, kind, type, through ?? type, member_name, hint, notFitting, extensions) + trailing;

            // A hint names a method, which is never a constant.
            if (hint.IsGiven)
                return FormatEmptyAnswer(kind, display,
                    missing + ExtensionsNotFitting(host, type, member_name, hint, extensions) +
                    RoutesOfMissing(host, kind, type, through ?? type, member_name, hint, namesType, extensions)) + trailing;

            // A constant leaves no reference to find, so whether the member is one is read from
            // the assembly that declares the type.
            var (typeFound, declared) = host.FindDeclaredField(type.LookupNames, member_name);
            if (declared is { IsConst: true })
            {
                ValidateKind(kind, SymbolCategory.Field);
                throw ConstantError(kind, declared, declared.ParentModule.AssemblyName);
            }
            return FormatEmptyAnswer(kind, display,
                missing + (typeFound
                    ? RoutesOfMissing(host, kind, type, through ?? type, member_name, hint, namesType, extensions)
                    : "\n" + ConstantNotRuledOut(type, member_name, namesType))) + trailing;
        }

        var listed = fieldAnswer?.Select(access => access.Symbol).ToList() ?? answer;
        if (NotCheckedAttributes(host, undecidedSets, () => host.AttributeToSource(listed), SetsIt) is { } notDecided)
            trailing = "\n" + notDecided + trailing;
        // The header writes ref for a parameter whose keyword the method's declaration would say,
        // and so does a field answer's mark for a method that receives the field's address.
        var fieldListings = fieldAnswer is null ? null : AccessListings(host, kind, fieldAnswer);
        IReadOnlyList<ISymbol> withKeywords =
            [.. named is null ? [] : new ISymbol[] { named },
             .. fieldListings is null ? [] : MarkedMethods(fieldListings, include_compiler_generated)];
        if (NotCheckedKeywords(host, withKeywords, includeCompilerGenerated: true) is { } keywords)
            trailing = "\n" + keywords + trailing;
        trailing = RoutesOf(host, kind, type, through ?? type, member_name, hint, group) + trailing;
        return (fieldListings is not null
            ? FormatAnswer(kind, display, fieldListings, include_compiler_generated, limit)
            : FormatExternalAnswer(host, kind, display, answer, include_compiler_generated, limit)) + trailing;
    }

    /// <summary>
    /// call_sites on a method of a type another assembly defines: every call the assembly makes
    /// to the overloads of <paramref name="member_name"/> it references, or to the one a hint
    /// selects, with what each call passes. The calls and their arguments are in this assembly;
    /// the parameters' names and defaults are in the other one, so a question by parameter is an
    /// error where that assembly was not read.
    /// </summary>
    private static string ExternalCallSites(AssemblyHost host, SymbolResolver.ExternalTypeName type,
        string member_name, SymbolResolver.MethodHint hint, string parameter_name, bool non_default_only, int limit,
        SymbolResolver.ExternalTypeName through = null)
    {
        CallSiteReport.RequireParameterName(parameter_name, non_default_only);
        var extensions = host.Resolver.ExtensionsNamed(type, member_name, hint);
        var (overloads, namesakes, missing, namesType, setterUses, constructorUses, notFitting) = host.ScanReferences<
            (IReadOnlyList<TypeUsageScanner.ReferencedMember>, IReadOnlyList<TypeUsageScanner.ReferencedMember>, string, bool,
            int, IReadOnlyDictionary<TypeUsageScanner.ReferencedMember, int>, OverloadsNotFitting)>(type, scan =>
        {
            var members = scan.ReferencedMembers();
            var setByName = scan.MembersSetByName();
            var simpleName = type.LookupNames[0].Name;
            IReadOnlyList<TypeUsageScanner.ReferencedMember> methods =
                hint.IsGiven ? null : OverloadsReferenced(members, member_name, simpleName);
            if (methods is null || methods.Count == 0)
            {
                // A hint selects one overload, and a name no method bears is another kind of
                // member or none, as for any other question about a member.
                var group = ResolveReferencedMember(members, setByName, type.Display, simpleName, member_name, hint,
                    extensions);
                if (group is not null)
                    ValidateKind(AnalysisKind.CallSites, group.Category);
                if (group?.NotFitting is not null)
                    return ([], [], null, true, 0, null, group.NotFitting);
                methods = group?.Parts ?? [];
            }
            // An attribute that sets a property by name calls its setter without any call, also
            // where no row of the assembly names the setter.
            var setter = SetterPropertyOf(member_name) is { } property
                && setByName.Contains(new AttributeArgumentReader.NamedArgument(false, property))
                ? scan.AttributeUses(new AttributeArgumentReader.NamedArgument(false, property))
                : 0;
            if (methods.Count == 0 && setter == 0)
            {
                var named = members.Count > 0 || setByName.Count > 0 || scan.IsNamed;
                return ([], [], DescribeMissingMember(host.Resolver, named || scan.IsCompilerStored, members, setByName,
                    type, member_name), named,
                    0, null, null);
            }
            // The members a method's name in the header is told apart from: every method of its
            // name the assembly references, before a hint selects one.
            IReadOnlyList<TypeUsageScanner.ReferencedMember> sameName = methods.Count == 0
                ? []
                : members.Where(m => !m.IsField && m.Name == methods[0].Name).ToList();
            IReadOnlyDictionary<TypeUsageScanner.ReferencedMember, int> applied = methods.ToDictionary(method => method,
                method => method.Name == ".ctor" ? scan.AttributeUses([method]) : 0);
            return (methods, sameName, null, true, setter, applied, null);
        });

        if (missing is not null || notFitting is not null)
        {
            // A member the type inherits is named in the code by the base type that declares it.
            if (namesType && host.Resolver.DeclaringBaseThrough(type, member_name, hint) is { } declaring)
                return ExternalCallSites(host, declaring, member_name, hint, parameter_name, non_default_only, limit,
                    through ?? type);
            if (notFitting is not null)
                return UnusedOverload(host, AnalysisKind.CallSites, type, through ?? type, member_name, hint, notFitting, extensions);
            return FormatEmptyAnswer(AnalysisKind.CallSites, $"{type.Display}.{member_name}",
                missing + ExtensionsNotFitting(host, type, member_name, hint, extensions) +
                RoutesOfMissing(host, AnalysisKind.CallSites, type, through ?? type, member_name, hint, namesType, extensions));
        }
        if (overloads.Count == 0)
            return $"No calls to {type.Display}.{member_name}" +
                RoutesOfMissing(host, AnalysisKind.CallSites, type, through ?? type, member_name, hint, namesType, extensions) +
                "\n" + CallSiteReport.NotShownAsAttribute(setterUses);

        if (overloads.FirstOrDefault(method => method.Called is null) is { } unread)
            throw new ArgumentException(
                $"The signature of {type.Display}.{unread.Name} cannot be decoded, so its calls cannot be told from " +
                "those of its overloads.");
        if (!string.IsNullOrEmpty(parameter_name) && host.FindExternalType(type.LookupNames) is null)
        {
            var reason = UnreadLibrary.Reason(
                type.LookupNames.Take(1).Select(name => (type.Display, host.UnreadLibrariesOf(name))));
            throw new ArgumentException(
                $"The names and defaults of the parameters of {type.Display}.{member_name} are in the library that " +
                $"defines {type.Display}, and {reason}; omit {ParameterNames.ParameterName} and " +
                $"{ParameterNames.NonDefaultOnly} to list every call with every argument.");
        }

        // Rows of two signatures can name one method, which is one target with the rows of both.
        var byMethod = overloads
            .GroupBy(method => method.Called, ReferenceEqualityComparer.Instance)
            .Select(group => (Method: (IMethod)group.Key, Parts: group.ToList()))
            .ToList();
        var targets = byMethod
            .Select(entry => new CallSiteFinder.ExternalTarget(entry.Method, [.. entry.Parts.SelectMany(part => part.References)]))
            .ToList();
        IReadOnlyList<TypeUsageScanner.ReferencedMember> PartsOf(IMethod method) =>
            byMethod.First(entry => ReferenceEquals(entry.Method, method)).Parts;
        // A method is named as the rows write it, as used_by names it, in full where another
        // method of its name would read alike.
        string Named(IMethod method)
        {
            var referenced = PartsOf(method)[0];
            return $"{type.Display}." + ReferenceFormatter.NameAmong(referenced,
                namesakes.Where(other => !ReferenceEquals(other, referenced)), (m, full) => Signature(m, full),
                (m, signature) => ReferenceFormatter.ReferenceNames($"{type.Display}.{signature}", m.Name));
        }
        int UsesAsAttribute(IMethod method) =>
            PartsOf(method).Sum(part => constructorUses[part]) + (method.Name == member_name ? setterUses : 0);
        var answer = CallSiteReport.Format(host, targets, type.Display, Named, parameter_name, non_default_only,
            limit, UsesAsAttribute, host.FindExternalType((through ?? type).LookupNames),
            NotCheckedRoute(host, type, member_name, overloads));
        // The line on keywords names only the methods the answer lists, which a parameter narrows.
        IReadOnlyList<ISymbol> listed = [.. targets.Select(target => target.Method)
            .Where(method => string.IsNullOrEmpty(parameter_name) || method.Parameters.Any(p => p.Name == parameter_name))];
        return NotCheckedKeywords(host, listed, includeCompilerGenerated: true) is { } keywords
            ? answer + "\n" + keywords
            : answer;
    }

    /// <summary>
    /// What the empty answer about a method this assembly does not reference on
    /// <paramref name="type"/> adds where <paramref name="extensions"/>, the extension methods of
    /// the name for the type, do not fit the hint either: a hint that leaves out the receiver, as
    /// the call does, would otherwise read as nothing using the extension method. An error where
    /// the libraries of the type and its base types were read, since the question then names no
    /// method. Where one of them was not, the type may have a method the hint fits, so the empty
    /// answer stands and names the extension methods, and a base type that was not read, whose
    /// method the code would name there.
    /// </summary>
    private static string ExtensionsNotFitting(AssemblyHost host, SymbolResolver.ExternalTypeName type,
        string member_name, SymbolResolver.MethodHint hint, IReadOnlyList<IMethod> extensions)
    {
        if (extensions.Count == 0)
            return "";
        var notRead = host.Resolver.BasesNotRead(type, member_name);
        if (notRead is null && host.Resolver.NoOverloadThrough(type, member_name, hint) is { } noOverload)
            throw noOverload;
        return $"\n{NoExtensionFits(hint, extensions)}" +
            (notRead is null ? "" : "\n" + notRead);
    }

    /// <summary>
    /// The answer to a hint that fits none of the methods of the name the assembly references on
    /// <paramref name="type"/>, a type of another assembly, <paramref name="notFitting"/>: nothing
    /// here uses the overload it names, where the type or a base type of it has one. The header
    /// names the hint, and the name with the type parameters in brackets it was asked with, since
    /// the bare name would deny the overloads that are used; lines name the members code reaches
    /// it through (<see cref="UsageRoutes.ForExternal"/>). An error where the libraries of the type
    /// and its base types were read and none has such a method, since the question then names none;
    /// where one of them was not read, a line says so. An error as well where the type's library was not read and a method
    /// the assembly references names a type parameter, which the reference numbers and only the
    /// library names: a hint that writes that name may mean the very method that is used.
    /// <paramref name="through"/> is the type the question names.
    /// </summary>
    private static string UnusedOverload(AssemblyHost host, AnalysisKind kind, SymbolResolver.ExternalTypeName type,
        SymbolResolver.ExternalTypeName through, string member_name, SymbolResolver.MethodHint hint, OverloadsNotFitting notFitting,
        IReadOnlyList<IMethod> extensions)
    {
        // The type's own name means its constructors here, which its unread library would not show.
        var name = notFitting.AreConstructors ? ".ctor" : member_name;
        var fitting = host.Resolver.OverloadsFitting(type, name, hint, out var notChecked);
        if (fitting.Count == 0 && (notChecked is null
            || (hint.HasPatterns && notFitting.NameTypeParameters && host.FindExternalType(type.LookupNames) is null)))
            throw notFitting.Error;
        string[] lines =
        [
            $"This assembly references no such overload. It references: {notFitting.Referenced}.",
            extensions.Count == 0 ? null : NoExtensionFits(hint, extensions),
            .. UsageRoutes.ForExternal(host, SymbolResolver.WithoutHidden(fitting), kind, host.FindExternalType(through.LookupNames)),
            notChecked,
        ];
        return FormatEmptyAnswer(kind, $"{type.Display}.{name} with {hint.Describe()}",
            string.Join("\n", lines.Where(line => line is not null)));
    }

    /// <summary>
    /// What the empty answer about a member this assembly references nothing by on
    /// <paramref name="type"/> ends with: the lines naming the members its code reaches it through,
    /// or the line saying that a library that was not read keeps them from being known, unless
    /// <see cref="ExtensionsNotFitting"/> named that library for <paramref name="extensions"/>.
    /// Nothing where the assembly does not name the type, since the answer then says so.
    /// <paramref name="through"/> is the type the question names.
    /// </summary>
    private static string RoutesOfMissing(AssemblyHost host, AnalysisKind kind, SymbolResolver.ExternalTypeName type,
        SymbolResolver.ExternalTypeName through, string member_name, SymbolResolver.MethodHint hint, bool namesType, IReadOnlyList<IMethod> extensions)
    {
        if (!namesType)
            return "";
        var members = host.Resolver.MembersThrough(type, member_name, hint, out var notChecked);
        if (extensions.Count > 0 && host.Resolver.BasesNotRead(type, member_name) is not null)
            notChecked = null;
        return Lines([.. UsageRoutes.ForExternal(host, members, kind, host.FindExternalType(through.LookupNames), namesInherited: true),
            .. notChecked is null ? [] : new[] { notChecked }]);
    }

    private static string Lines(IEnumerable<string> lines) => string.Concat(lines.Select(line => "\n" + line));

    /// <summary>
    /// What the answer about <paramref name="found"/>, a member of <paramref name="type"/> this
    /// assembly references, ends with: the lines naming the members its code reaches the member
    /// through as well, asked of <paramref name="through"/>, the type the question names, or the
    /// line saying that the library not read keeps them from being known. Nothing for a field,
    /// which nothing else reaches. A property only attributes set, by its name, has no row to know
    /// it by, so it is looked up in its library.
    /// </summary>
    private static string RoutesOf(AssemblyHost host, AnalysisKind kind, SymbolResolver.ExternalTypeName type,
        SymbolResolver.ExternalTypeName through, string member_name, SymbolResolver.MethodHint hint,
        ReferencedMemberGroup found)
    {
        if (found.Category == SymbolCategory.Field)
            return "";
        IReadOnlyList<IMember> members = found.Parts.Count == 0
            ? host.Resolver.MembersThrough(type, member_name, hint, out _)
            : [.. found.Parts
                .Select(part => part.Called?.MemberDefinition as IMethod)
                .Select(method => found.Category == SymbolCategory.Method ? method : method?.AccessorOwner)
                .Where(member => member?.DeclaringTypeDefinition is not null)
                .Distinct()];
        var notChecked = NotCheckedRoute(host, type, member_name, found.Parts);
        return Lines([.. UsageRoutes.ForExternal(host, members, kind, host.FindExternalType(through.LookupNames)),
            .. notChecked is null ? [] : new[] { notChecked }]);
    }

    /// <summary>
    /// The line saying that code may reach a member of <paramref name="type"/> another way, where
    /// the type's library was not read; null where it was, and where each of
    /// <paramref name="parts"/>, the methods the answer is about, is static or a constructor, which
    /// implements and overrides nothing.
    /// </summary>
    private static string NotCheckedRoute(AssemblyHost host, SymbolResolver.ExternalTypeName type, string member_name,
        IReadOnlyList<TypeUsageScanner.ReferencedMember> parts) =>
        host.FindExternalType(type.LookupNames) is not null
        || (parts.Count > 0 && parts.All(part => part.Name == ".ctor" || part.Called is { IsStatic: true }))
            ? null
            : host.Resolver.RouteNotChecked(type, member_name);

    private static string NoExtensionFits(SymbolResolver.MethodHint hint, IReadOnlyList<IMethod> extensions) =>
        $"No extension method of the name matches {hint.Describe()} either. " +
        $"Available: {ReferenceFormatter.FormatMethodList(extensions)}.";

    /// <summary>
    /// The methods of <paramref name="name"/> the assembly references on a type of another
    /// assembly, without a hint, as <see cref="ResolveReferencedMember"/> reads a method name:
    /// type parameters in brackets select a generic method by their count, a name without them
    /// means the methods without type parameters where the name has both, and the type's own
    /// name, <paramref name="simpleTypeName"/>, its constructors where no method bears it.
    /// </summary>
    private static List<TypeUsageScanner.ReferencedMember> OverloadsReferenced(
        IReadOnlyList<TypeUsageScanner.ReferencedMember> members, string name, string simpleTypeName)
    {
        var methods = members.Where(m => !m.IsField).ToList();
        if (!methods.Any(m => m.Name == name) && SymbolResolver.ReadTypeArgumentCount(name) is (var bare, { } count))
            return methods.Where(m => m.Name == bare && m.TypeParameterCount == count).ToList();
        var named = methods.Where(m => m.Name == name).ToList();
        if (named.Any(m => m.TypeParameterCount == 0))
            return named.Where(m => m.TypeParameterCount == 0).ToList();
        if (named.Count == 0 && name == simpleTypeName)
            return methods.Where(m => m.Name == ".ctor").ToList();
        return named;
    }

    /// <summary>
    /// The property whose setter <paramref name="memberName"/> names, or null for a name that
    /// is no setter's.
    /// </summary>
    private static string SetterPropertyOf(string memberName) =>
        memberName.Length > SetterPrefix.Length && memberName.StartsWith(SetterPrefix, StringComparison.Ordinal)
            ? memberName[SetterPrefix.Length..]
            : null;

    private const string SetterPrefix = "set_";

    /// <summary>
    /// The lines an answer about a member of a type from another assembly ends with for the
    /// attribute classes that set a member of one of <paramref name="names"/> and whose own
    /// class or a base class of it ILens could not read: whether such a class inherits the name
    /// from the type asked about is recorded in its assembly alone. One line for each name and
    /// each library whose classes were not read, with the reason (<see cref="UnreadLibrary"/>),
    /// or null when there is none.
    /// </summary>
    private static string NotCheckedInherited(TypeUsageScanner scan, SymbolResolver.ExternalTypeName type,
        params string[] names)
    {
        var lines = names
            .Where(name => name is not null)
            .SelectMany(name => scan.SetByName.NotRead(name)
                .OrderBy(unread => unread.Unread.TypeName, StringComparer.Ordinal)
                .GroupBy(unread => unread.Unread.Libraries, UnknownKeywords.SameLibraries)
                .Select(library =>
                {
                    var classes = library.Select(unread => unread.Class).Distinct().Order(StringComparer.Ordinal).ToList();
                    var reason = UnreadLibrary.Reason(
                        library.Select(unread => (unread.Unread.TypeName, unread.Unread.Libraries)));
                    return (Reason: reason,
                        Line: $"Not checked: whether {string.Join(", ", classes)} {(classes.Count == 1 ? "inherits" : "inherit")} " +
                            $"{name} from {type.Display}; {reason}");
                })
                .OrderBy(line => line.Reason, StringComparer.Ordinal)
                .Select(line => line.Line))
            .ToList();
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    /// <summary>
    /// True if the assembly names the type anywhere, so an empty answer is an ordinary one.
    /// A reference row settles it at once; a core type written as a type code, or a type named
    /// only by a <c>typeof</c> in an attribute, takes a scan for any use. The class of an attribute
    /// the compiler never writes a row for, and an enum such an attribute takes, count as named
    /// (<see cref="CompilerStoredAttributes"/>): where nothing uses it, the empty answer is the whole
    /// answer.
    /// </summary>
    private static bool IsNamedAnywhere(TypeUsageScanner scan, AnalysisKind askedAlready) =>
        scan.IsReferenced || scan.IsCompilerStored || (askedAlready != AnalysisKind.UsedBy && scan.UsedBy().Count > 0);

    /// <summary>
    /// <see cref="FormatAnswer(AnalysisKind, string, IReadOnlyList{ISymbol}, bool, int)"/> for results
    /// <see cref="TypeUsageScanner"/> found, which
    /// name the method a use sits in even when the compiler generated it; a kind that asks who
    /// uses the symbol reports such a use under the member it was written in.
    /// </summary>
    private static string FormatExternalAnswer(AssemblyHost host, AnalysisKind kind, string subject,
        IReadOnlyList<ISymbol> results, bool includeCompilerGenerated, int limit) =>
        FormatAnswer(kind, subject, AnalysisDispatch.AsksWhoUses(kind) ? host.AttributeToSource(results) : results,
            includeCompilerGenerated, limit);

    /// <summary>A member of a type from another assembly, as the assembly's references show it.</summary>
    /// <param name="Parts">
    /// The referenced members it stands for: one method, the rows of one field, or a property's
    /// or event's accessors.
    /// </param>
    /// <param name="SetByName">
    /// The field or property attributes set by name that it stands for: the member itself, or
    /// for a setter its property. Null when no attribute sets it that way.
    /// </param>
    /// <param name="NotFitting">
    /// The methods of the name the assembly references where a hint fits none of them, with
    /// <paramref name="Parts"/> empty; null otherwise.
    /// </param>
    private sealed record ReferencedMemberGroup(
        SymbolCategory Category, string Display, IReadOnlyList<TypeUsageScanner.ReferencedMember> Parts,
        AttributeArgumentReader.NamedArgument? SetByName = null, OverloadsNotFitting NotFitting = null);

    /// <summary>
    /// The methods of a name the assembly references on a type of another assembly, as an answer
    /// lists them, where a hint fits none of them, and the error for a hint that fits no method of
    /// the type either (<see cref="UnusedOverload"/>).
    /// </summary>
    /// <param name="NameTypeParameters">Whether the signature of one of them names a type parameter.</param>
    private sealed record OverloadsNotFitting(string Referenced, bool AreConstructors, bool NameTypeParameters,
        ArgumentException Error);

    /// <summary>
    /// The member of a type from another assembly that <paramref name="name"/> names, by the
    /// rules <see cref="SymbolResolver.ResolveMember"/> applies to a type the assembly defines:
    /// a hint selects one method overload, and without one a name found as more than one kind
    /// of member, or as several overloads, is an error listing them. A property or event is
    /// recognized by its accessors, the only part of it another assembly references. A field
    /// or property among <paramref name="setByName"/>, which attributes set by name, is known
    /// from their bytes, whether or not a row references it, and so is such a property's setter.
    /// The type's own name, <paramref name="simpleTypeName"/>, means its constructors when no
    /// member of that name is referenced. <paramref name="extensions"/>, the assembly's extension
    /// methods of the name for the type, are listed in the error for a hint that fits no method.
    /// Returns null when the assembly references no member of that name. A hint that fits none of
    /// the methods it references may name one it does not use, which
    /// <see cref="ReferencedMemberGroup.NotFitting"/> leaves to the caller, unless the signature of
    /// one of them cannot be decoded, which may be the method meant.
    /// </summary>
    private static ReferencedMemberGroup ResolveReferencedMember(
        IReadOnlyList<TypeUsageScanner.ReferencedMember> members,
        IReadOnlyList<AttributeArgumentReader.NamedArgument> setByName, string typeDisplay, string simpleTypeName,
        string name, SymbolResolver.MethodHint hint, IReadOnlyList<IMethod> extensions)
    {
        // Type parameters in brackets select a generic method by their count, and a name without
        // brackets the methods without type parameters where the name has one, unless a hint
        // none of those satisfies asks for a generic one, as SymbolResolver reads a method name.
        if (!members.Any(m => m.Name == name) && SymbolResolver.ReadTypeArgumentCount(name) is (var bare, { } count))
        {
            var generic = members.Where(m => !m.IsField && m.Name == bare && m.TypeParameterCount == count).ToList();
            if (generic.Count == 0)
                return null;
            // A method whose signature cannot be decoded has no count of type parameters to tell, so
            // it may be the one a hint means.
            if (hint.IsGiven)
                generic.AddRange(members.Where(m => m.Name == bare && m.SignatureUnread));
            return ResolveReferencedMember(generic, [], typeDisplay, simpleTypeName, bare, hint, extensions);
        }
        // The members of the name a header is told apart from, before any of them is left out.
        var namesakes = members.Where(m => !m.IsField && m.Name == name).ToList();
        // A hint is held exactly first, wherever a fit is found, and only then loosely, as
        // SymbolResolver holds one.
        var exact = hint.HasPatterns && namesakes.Any(m => SatisfiesHint(m, hint, exact: true));
        var plain = namesakes.Where(m => m.TypeParameterCount == 0).ToList();
        if (plain.Count > 0 && (!hint.IsGiven || plain.Any(m => SatisfiesHint(m, hint, exact))))
            members = members.Where(m => m.IsField || m.Name != name || m.TypeParameterCount == 0).ToList();

        var methods = members.Where(m => !m.IsField && m.Name == name).ToList();
        var fields = members.Where(m => m.IsField && m.Name == name).ToList();
        var propertyAccessors = Named("get_" + name).Concat(Named("set_" + name)).ToList();
        var eventAccessors = Named("add_" + name).Concat(Named("remove_" + name)).ToList();
        var fieldSet = SetByName(isField: true, name);
        var propertySet = SetByName(isField: false, name);
        var setterSet = SetterPropertyOf(name) is { } property ? SetByName(isField: false, property) : null;
        var kinds = new List<SymbolCategory>();
        if (methods.Count > 0 || setterSet is not null) kinds.Add(SymbolCategory.Method);
        if (fields.Count > 0 || fieldSet is not null) kinds.Add(SymbolCategory.Field);
        if (propertyAccessors.Count > 0 || propertySet is not null) kinds.Add(SymbolCategory.Property);
        if (eventAccessors.Count > 0) kinds.Add(SymbolCategory.Event);

        if (kinds.Count == 0 && name == simpleTypeName && members.Any(m => !m.IsField && m.Name == ".ctor"))
            return ResolveReferencedMember(members, setByName, typeDisplay, simpleTypeName, ".ctor", hint, extensions);

        if (hint.IsGiven)
        {
            var others = kinds.Where(k => k != SymbolCategory.Method).ToList();
            // Without the hint the question would be about the member the type has, not about an
            // extension method of its name.
            if (methods.Count == 0 && extensions.Count > 0 && (others.Count > 0 || setterSet is not null))
                throw NoOverload();
            if (methods.Count == 0 && others.Count > 0)
                throw new ArgumentException(
                    $"Member '{name}' on {typeDisplay} is referenced here only as " +
                    $"{string.Join(" or ", others.Select(k => k == SymbolCategory.Event ? "an event" : "a " + k.ToString().ToLowerInvariant()))}, " +
                    $"not as a method; {HintParameters} select a method overload, so omit them.");
            // A setter only attributes use has no reference row whose parameters a hint could
            // be held against, and "not referenced" would read as nothing using it.
            if (methods.Count == 0 && setterSet is { } setOnly)
                throw new ArgumentException(
                    $"'{name}' on {typeDisplay} is known here only from the attributes that set {setOnly.Name} by name, " +
                    $"which hold no parameter list to select by; omit {HintParameters}.");
            if (methods.Count == 0)
                return null;
            var satisfying = methods.Where(m => SatisfiesHint(m, hint, exact)).ToList();
            // A reference numbers the type parameters its declaration names, so a hint that writes
            // them as declared, T for !0, fits the declaration alone.
            if (satisfying.Count == 0)
                satisfying = methods.Where(m => DeclarationFits(m, exact: true)).ToList();
            if (satisfying.Count == 0)
                satisfying = methods.Where(m => DeclarationFits(m, exact: false)).ToList();
            if (satisfying.Count == 1)
                return Method(satisfying[0]);
            if (satisfying.Count == 0 && !methods.Any(m => m.SignatureUnread))
                return new(SymbolCategory.Method, $"{typeDisplay}.{name}", [],
                    NotFitting: new(List(methods), name == ".ctor",
                        methods.Any(m => m.ParameterTypes.Append(m.ReturnType).Any(TypeWalker.NamesTypeParameter)),
                        NoOverload()));
            throw satisfying.Count == 0
                ? NoOverload()
                : new ArgumentException($"'{name}' on {typeDisplay} has {satisfying.Count} matching overloads; {Advice(satisfying)}: {List(satisfying)}.");

            bool DeclarationFits(TypeUsageScanner.ReferencedMember method, bool exact) =>
                method.Called?.MemberDefinition is IMethod declared && hint.Fits(declared, exact);

            ArgumentException NoOverload()
            {
                var available = new List<string>();
                if (methods.Count > 0)
                    available.Add(List(methods));
                if (extensions.Count > 0)
                    available.Add(ReferenceFormatter.FormatMethodList(extensions));
                return new($"No overload of '{name}' on {typeDisplay} matches {hint.Describe()}. " +
                    $"Available: {string.Join(", ", available)}.");
            }
        }

        if (kinds.Count == 0)
            return null;
        if (kinds.Count > 1)
            throw new ArgumentException(
                $"Member '{name}' on {typeDisplay} is ambiguous — it exists as more than one member kind " +
                $"({string.Join(", ", kinds)}). Pass a {ParameterNames.ParameterCount} / {ParameterNames.ParameterTypes} hint if you mean the method.");
        if (kinds[0] == SymbolCategory.Method && methods.Count > 1)
            throw new ArgumentException(
                $"'{name}' on {typeDisplay} has {methods.Count} matching overloads; {Advice(methods)}: {List(methods)}.");

        return kinds[0] switch
        {
            SymbolCategory.Method when methods.Count == 0 => new(SymbolCategory.Method, $"{typeDisplay}.{name}", [], setterSet),
            SymbolCategory.Method => Method(methods[0]),
            SymbolCategory.Field => new(SymbolCategory.Field, $"{typeDisplay}.{name}", fields, fieldSet),
            SymbolCategory.Property => new(SymbolCategory.Property, $"{typeDisplay}.{name}", propertyAccessors, propertySet),
            _ => new(SymbolCategory.Event, $"{typeDisplay}.{name}", eventAccessors),
        };

        IEnumerable<TypeUsageScanner.ReferencedMember> Named(string accessorName) =>
            members.Where(m => !m.IsField && m.Name == accessorName);
        AttributeArgumentReader.NamedArgument? SetByName(bool isField, string memberName) =>
            setByName.Contains(new(isField, memberName)) ? new(isField, memberName) : null;
        // The header names the method in full where another method of its name would read alike,
        // or where a short name in its line, its class included, would stand for two classes.
        ReferencedMemberGroup Method(TypeUsageScanner.ReferencedMember method) =>
            new(SymbolCategory.Method,
                $"{typeDisplay}.{ReferenceFormatter.NameAmong(method, namesakes, (m, full) => Signature(m, full), Names)}",
                [method], setterSet);
        string List(IReadOnlyList<TypeUsageScanner.ReferencedMember> overloads)
        {
            var line = ReferenceFormatter.Distinguishing(overloads,
                m => $"{typeDisplay}.{Signature(m, full: false)}", m => $"{typeDisplay}.{Signature(m, full: true)}",
                m => Names(m, Signature(m, full: true)));
            return string.Join(", ", overloads.Select(line));
        }
        // A referenced method's line, read with its class, which the answer writes before it.
        ReferenceFormatter.LineNames Names(TypeUsageScanner.ReferencedMember method, string signature) =>
            ReferenceFormatter.ReferenceNames($"{typeDisplay}.{signature}", method.Name);
        string Advice(IReadOnlyList<TypeUsageScanner.ReferencedMember> candidates) =>
            SymbolResolver.OverloadAdvice(candidates
                .Select(m => (new string(',', m.TypeParameterCount), Parameters(m, full: true),
                    m.ReturnType is null ? "" : ReferenceFormatter.FormatTypeRef(m.ReturnType, full: true)))
                .ToList(), hint);
    }

    /// <summary>The parameters a hint selects a method overload by, as an error names them.</summary>
    private const string HintParameters =
        $"{ParameterNames.ParameterCount}, {ParameterNames.ParameterTypes} and {ParameterNames.ReturnType}";

    /// <summary>
    /// A referenced method's name and parameter list. The types are those of the reference
    /// row, and a parameter passed by reference takes the keyword of the method's declaration,
    /// which the row does not hold, or <c>ref</c> where no declaration was read. A generic
    /// method's type parameters are written unbound, <c>Make&lt;&gt;</c>, as the type's are, since
    /// their names are in the other assembly and the row numbers them. A conversion operator is
    /// followed by its return type, as <see cref="ReferenceFormatter.FormatMethodReference(IMethod)"/>
    /// writes one, and with <paramref name="full"/> every type is written in full.
    /// </summary>
    private static string Signature(TypeUsageScanner.ReferencedMember method, bool full) =>
        $"{method.Name}{(method.TypeParameterCount > 0 ? $"<{new string(',', method.TypeParameterCount - 1)}>" : "")}" +
        $"({Parameters(method, full)})" +
        (ReferenceFormatter.IsConversionOperator(method.Name) && method.ReturnType is { } returnType
            ? " → " + ReferenceFormatter.FormatTypeRef(returnType, full)
            : "");

    /// <summary>A referenced method's parameter list, as <see cref="Signature"/> writes it.</summary>
    private static string Parameters(TypeUsageScanner.ReferencedMember method, bool full) =>
        method.SignatureUnread ? "?" : string.Join(", ", method.ParameterTypes.Select((type, index) =>
            (type is ByReferenceType ? Keyword(method.Called, index) : "") + ReferenceFormatter.FormatTypeRef(type, full)));

    private static string Keyword(IMethod called, int index) =>
        called is not null && index < called.Parameters.Count
            && ParameterPassing.Of(called.Parameters[index]) is { ByReference: true } passing
            ? ReferenceFormatter.PassingKeyword(passing)
            : "ref ";

    /// <summary>
    /// True if the method satisfies the hint, exactly or loosely, as
    /// <see cref="SymbolResolver.MethodHint.Fits(IReadOnlyList{IType}, IType, bool)"/> holds it.
    /// </summary>
    private static bool SatisfiesHint(TypeUsageScanner.ReferencedMember method, SymbolResolver.MethodHint hint,
        bool exact) =>
        method.SignatureUnread ? !hint.IsGiven : hint.Fits(method.ParameterTypes, method.ReturnType, exact);

    /// <summary>
    /// Why a member name the assembly references nothing by finds nothing. It names the members
    /// of the type the assembly does reference, those attributes set by name among them, since
    /// no other tool can list them and a misspelled or miscased name would otherwise read as an
    /// unused member. <paramref name="namesType"/> says whether the assembly names the type
    /// anywhere.
    /// </summary>
    private static string DescribeMissingMember(SymbolResolver resolver, bool namesType,
        IReadOnlyList<TypeUsageScanner.ReferencedMember> members,
        IReadOnlyList<AttributeArgumentReader.NamedArgument> setByName, SymbolResolver.ExternalTypeName type,
        string member_name)
    {
        if (members.Count == 0 && setByName.Count == 0)
            return namesType
                ? $"This assembly references no member of {type.Display}."
                : NotNamedHere(resolver, type, type.Display);
        var names = members.Select(m => MemberNameOf(m.Name)).Concat(setByName.Select(m => m.Name))
            .Distinct().Order(StringComparer.Ordinal);
        return $"This assembly references no member {member_name} of {type.Display}. " +
            $"It references: {string.Join(", ", names)}.";

        static string MemberNameOf(string name)
        {
            foreach (var prefix in new[] { "get_", "set_", "add_", "remove_" })
            {
                if (name.Length > prefix.Length && name.StartsWith(prefix, StringComparison.Ordinal))
                    return name[prefix.Length..];
            }
            return name;
        }
    }

    private static void ValidateKind(AnalysisKind kind, SymbolCategory category)
    {
        if (AnalysisDispatch.AppliesTo(kind).Contains(category))
            return;

        var valid = string.Join(", ", AnalysisDispatch.KindsFor(category).Select(k => k.ToSchemaName()));
        throw new ArgumentException(
            $"Analysis kind '{kind.ToSchemaName()}' is not valid for {category}. " +
            $"Valid kinds for {category}: {valid}.");
    }
}
