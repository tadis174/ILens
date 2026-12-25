using ICSharpCode.Decompiler.TypeSystem;

namespace ILens;

/// <summary>
/// The lines an answer about who uses a member ends with when code can reach the member
/// without naming it: through an interface member it implements, and through the declaration
/// it overrides. The answer lists only what names the member itself, so without these lines
/// an empty one would read as proof that nothing reaches the member.
/// </summary>
public static class UsageRoutes
{
    /// <summary>
    /// The lines for <paramref name="member"/>, a member of the inspected assembly, none when
    /// it neither implements nor overrides. <paramref name="listsCalls"/> is passed on to
    /// <see cref="ReferenceFormatter.FormatOverrideRoute"/>.
    /// </summary>
    /// <remarks>
    /// A member can have both lines: an override is the member a class binds an interface
    /// member to where the declaration it overrides implements nothing, as in a class that
    /// lists the interface below the class that introduced the virtual member. What the member
    /// implements is read as <c>implements</c> reads it
    /// (<see cref="AssemblyHost.FindImplementedInterfaceMembers"/>). Where a base type of its
    /// class, or of a class below that can bind it, was not read, the line that names interface
    /// members may be missing or incomplete, and a last line says so, since its absence would
    /// read as "implements nothing".
    /// </remarks>
    public static IReadOnlyList<string> For(AssemblyHost host, IMember member, bool listsCalls)
    {
        var lines = new List<string>();
        var (implemented, unread) = host.FindImplementedInterfaceMembers(member);
        if (ReferenceFormatter.FormatImplementationRoute(implemented.Select(found => found.Member)) is { } implementation)
            lines.Add(implementation);
        if (ReferenceFormatter.FormatOverrideRoute(member, listsCalls) is { } overridden)
            lines.Add(overridden);
        if (unread.Count > 0)
            lines.Add(
                $"Not checked: whether it implements {(implemented.Count == 0 ? "an interface member" : "more interface members")}; " +
                UnreadLibrary.Reason(unread.Select(unreadBase => (unreadBase.TypeName, unreadBase.Libraries))));
        return lines;
    }

    /// <summary>
    /// The lines for <paramref name="members"/>, the members of a type another assembly defines
    /// that a question of <paramref name="kind"/> is about, as the decompiler's type system holds
    /// them. A line names only what the inspected assembly names
    /// (<see cref="AssemblyHost.NamesMethod"/>), since its code reaches a member no other way, and
    /// asking about any other member would find nothing: a property or an event by the accessors
    /// the kind asks about. <paramref name="asked"/> is the type the question names, null where it
    /// was not read, whose assembly's classes can bind an interface to a member it inherits. With
    /// <paramref name="namesInherited"/>, a member a base type of it declares has a line of its
    /// own, since code names it there.
    /// </summary>
    /// <remarks>
    /// What could not be read is left out for a member of <c>System.Object</c>: every class derives
    /// from it, so one unread interface anywhere would put the line on each answer about ToString.
    /// </remarks>
    public static IReadOnlyList<string> ForExternal(AssemblyHost host, IReadOnlyList<IMember> members, AnalysisKind kind,
        ITypeDefinition asked, bool namesInherited = false)
    {
        var lines = new List<string>();
        if (namesInherited && ReferenceFormatter.FormatInheritedRoute(members.Where(member =>
                member.DeclaringTypeDefinition?.Equals(asked) == false && IsNamed(member))) is { } inherited)
            lines.Add(inherited);
        var implemented = new List<IMember>();
        var unread = new Dictionary<string, UnreadBase>(StringComparer.Ordinal);
        foreach (var member in members)
        {
            var (found, notRead) = host.FindInterfaceMembersImplementedElsewhere(member, asked);
            implemented.AddRange(found.Select(entry => entry.Member));
            if (member.DeclaringTypeDefinition?.KnownTypeCode == KnownTypeCode.Object)
                continue;
            foreach (var type in notRead)
                unread.TryAdd(type.TypeName, type);
        }
        var named = implemented.Where(IsNamed).ToList();
        if (ReferenceFormatter.FormatImplementationRoute(named) is { } implementation)
            lines.Add(implementation);
        lines.AddRange(ReferenceFormatter.FormatExternalOverrideRoutes(members, IsNamed));
        if (unread.Count > 0)
            lines.Add(
                $"Not checked: whether it implements {(named.Count == 0 ? "an interface member" : "more interface members")}; " +
                UnreadLibrary.Reason(unread.Values.Select(type => (type.TypeName, type.Libraries))));
        return lines;

        bool IsNamed(IMember member) => AccessorsOf(member).Any(accessor => accessor is not null && host.NamesMethod(accessor));

        IReadOnlyList<IMethod> AccessorsOf(IMember member) => member switch
        {
            IMethod method => [method],
            IProperty property when kind == AnalysisKind.ReadBy => [property.Getter],
            IProperty property when kind == AnalysisKind.AssignedBy => [property.Setter],
            IProperty property => [property.Getter, property.Setter],
            IEvent @event => [@event.AddAccessor, @event.RemoveAccessor],
            _ => [],
        };
    }
}
