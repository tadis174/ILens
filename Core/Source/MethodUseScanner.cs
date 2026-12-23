using System.Reflection.Metadata;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.Disassembler;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using ICSharpCode.Decompiler.TypeSystem.Implementation;

namespace ILens;

/// <summary>
/// Finds what a method's code uses, for uses: the fields and methods its instructions name,
/// each as the code names it, with its type arguments, and the types the code names itself.
/// </summary>
/// <remarks>
/// <para>
/// A type is one the code names itself where C# source writes it at that place: in a cast, a
/// type test, an array creation, a <c>default</c> or <c>new</c> of a struct, a <c>sizeof</c>
/// and a <c>typeof</c>. A type the compiler writes into an instruction without the source
/// naming it there is not read: boxing a value, reaching into an array of structs, or a call
/// on a struct, which every <c>foreach</c> over a list makes on its enumerator. Nor are the
/// types of the locals or those in the signatures of the members used, which <c>used_by</c>
/// on a type counts and which would double an answer, mostly with <c>System.Void</c>,
/// <c>System.Boolean</c> and <c>System.Int32</c> (measured 2026-10-11 on 15,071 answers of
/// three assemblies). From a type that is built from others each named type is taken, so a
/// cast to <c>Rack&lt;Part&gt;</c> gives <c>Rack&lt;&gt;</c> and <c>Part</c>, and a type
/// parameter gives nothing.
/// </para>
/// <para>
/// In two places the compiler writes one of the instructions read here although the source
/// names no type there, and each gives a line like the others, since the compiled code does
/// not tell them apart: it creates the array a call passes to a <c>params</c> parameter,
/// which gives the element type, and it sets a nullable to null as a <c>default</c> of
/// <c>Nullable&lt;T&gt;</c>.
/// </para>
/// <para>
/// What the compiler adds to make a method asynchronous is told apart and comes back as a
/// <see cref="CompilerUse"/>: the calls on the builder that starts and completes the task,
/// the calls that ask an awaited value whether it is done and fetch its result, the
/// <c>GetAwaiter</c> call an <c>await</c> compiles to, and the awaiter's type, which the
/// compiler clears as a <c>default</c> is written. The class the compiler generates for the
/// method keeps the builder and each awaiter in a field, and for an async iterator the
/// pending result as well, so the types of those fields say whose members these are, for an
/// awaiter of any name. This holds in the methods of that class and in the method that
/// starts it, the asked method or an async lambda in it; what the class's constructor uses
/// is the compiler's as a whole, which is the base constructor in a debug build. A
/// <c>GetAwaiter</c> or <c>GetResult</c> the author writes there on an awaiter type that an
/// <c>await</c> of the same method uses is taken for the compiler's as well: the compiled
/// code shows the same calls for both. What the compiler adds without such a field stays a
/// line: the rethrow after an awaited disposal, which an <c>await foreach</c> brings.
/// </para>
/// <para>
/// F# compiles a <c>task { }</c> and the other resumable code of FSharp.Core into a struct of
/// its own naming that implements <c>IResumableStateMachine&lt;TData&gt;</c>, and keeps the
/// builder in the data it carries, so its machinery is told by its shape
/// (<see cref="AddResumableMachinery"/>), and the function that starts it is found by any field
/// of the struct it sets. What the handler of the outermost catch in a state machine's
/// <c>MoveNext</c> names is the compiler's as well, in both languages: the compiler puts the
/// whole body in that block to fail the task with what it throws, and F#'s handler casts the
/// object it catches to <c>System.Exception</c>, where C#'s catch names that type in the
/// handler's row, which the scan does not read.
/// </para>
/// <para>
/// A read or write of the field that holds an event's subscribers is a use of the event
/// (<see cref="CompilerGeneratedFilter.EventOf"/>): raising an event reads that field, which
/// C# source and VB's <c>RaiseEvent</c> both name by the event's name, and the field counts as
/// generated, so naming it would leave the raise out of an answer that hides what the
/// compiler generated.
/// </para>
/// <para>
/// A read or write of the field that holds the value of a property whose accessors a compiler
/// wrote is a use of the property in the same way
/// (<see cref="CompilerGeneratedFilter.PropertyOf"/>), outside the property's own accessors: C#
/// writes the property where a constructor sets a get-only one and where an initializer sets
/// one, VB code names the field <c>_X</c> itself, and F# reads and writes the field of a
/// <c>member val</c>, a record, a union case or a module value wherever its source names the
/// property. Inside the accessors, the lambdas they hold
/// included, the field is the property's own storage, which the decompiled code writes as
/// <c>get;</c>, <c>set;</c> or <c>field</c>, so it stays a generated field there and uses on
/// the property does not list the property itself.
/// </para>
/// <para>
/// Each of the method's parts (<see cref="AssemblyHost.MethodParts"/>) is read with its own
/// type parameters, those of its class and its own. A type parameter then resolves to the one
/// the source names, <c>List&lt;T&gt;.Add(T)</c>, and a member the method and one of its
/// lambdas both use prints alike for both, since the compiler copies the names of the type
/// parameters into the classes it generates.
/// </para>
/// <para>
/// This stands in for ILSpyX's <c>MethodUsesAnalyzer</c>, whose <c>ScanMethod</c> reads the
/// fields, the methods and the <c>typeof</c> and resolves every token with an empty generic
/// context (read in ICSharpCode.ILSpyX 9.1.0.7988). A type parameter then has no owner and
/// arrives as a number, <c>List&lt;!0&gt;.Add(!0)</c>, and a lambda's class numbers a
/// method's type parameter differently than the method does, so one member came back as two.
/// The analyzer is internal and reads all parts in one pass, so its results do not say which
/// part's numbering they carry. It also reads no other instruction that names a type, and
/// lists a type only when it finds the type's definition. An ILSpyX whose analyzer resolves
/// each part in its own context could give the member lines again; the types would still
/// come from here.
/// </para>
/// </remarks>
public static class MethodUseScanner
{
    /// <summary>
    /// What the bodies of <paramref name="parts"/>, methods of <paramref name="module"/>, use.
    /// A symbol several instructions name is listed once for each. A method read from a member
    /// reference row is listed as <paramref name="calls"/> reads it (<see cref="CallRows"/>), which
    /// records the row where the method's keyword is unknown. <paramref name="owner"/> is the row
    /// of the property or event whose accessor the parts are or were written in, or nil, so that
    /// the property's own backing field stays a field. Not thread-safe: the caller holds the
    /// host's lock.
    /// </summary>
    public static IReadOnlyList<ISymbol> Scan(MetadataModule module, IEnumerable<MethodDefinitionHandle> parts,
        CallRows calls, EntityHandle owner)
    {
        var used = new List<ISymbol>();
        foreach (var part in parts)
            ScanBody(module, part, used, calls, owner);
        return used;
    }

    private static void ScanBody(MetadataModule module, MethodDefinitionHandle handle, List<ISymbol> used,
        CallRows calls, EntityHandle owner)
    {
        var file = module.MetadataFile;
        var definition = file.Metadata.GetMethodDefinition(handle);
        if (!definition.HasBody())
            return;

        var method = module.GetDefinition(handle);
        var context = new GenericContext(method.DeclaringTypeDefinition?.TypeParameters, method.TypeParameters);
        // Each with whether the compiler's handler around MoveNext's body names it.
        var members = new List<(IEntity Member, bool InHandler)>();
        var named = new List<(IType Type, bool InHandler)>();
        var unread = new List<(UnreadMember Member, bool InHandler)>();

        // The machinery of the async method this part belongs to: of the generated class that
        // declares it, and of each one it starts, which it does by setting up the builder.
        var machinery = new HashSet<FullTypeName>();
        var inGeneratedClass = AddMachineryOf(method.DeclaringTypeDefinition, machinery);
        // F#'s machinery, unlike C#'s, stands in the decompiled code (CompilerUse.ShownInCode).
        var shown = method.DeclaringTypeDefinition is { } declaringClass && IsResumable(declaringClass);
        // The instructions of the handler that catches what the method's body throws and fails
        // the task with it, which the compiler wraps the whole body of MoveNext in.
        var outerHandler = (Start: -1, End: -1);
        // The classes whose fields the code names, each asked once whether it is F#'s state machine.
        var classesRead = new HashSet<FullTypeName>();
        // Whether each type whose members F#'s state machine names is a builder, asked once.
        var builders = new Dictionary<FullTypeName, bool>();
        try
        {
            var body = file.GetMethodBody(definition.RelativeVirtualAddress);
            if (inGeneratedClass && method.Name == "MoveNext")
                outerHandler = OuterHandler(body);
            var reader = body.GetILReader();
            while (reader.RemainingBytes > 0)
            {
                var offset = reader.Offset;
                var opCode = reader.DecodeOpCode();
                if (!NamesASymbol(opCode))
                {
                    reader.SkipOperand(opCode);
                    continue;
                }
                var token = MetadataTokenHelpers.EntityHandleOrNil(reader.ReadInt32());
                if (!token.IsNil)
                    Resolve(token, offset >= outerHandler.Start && offset < outerHandler.End);
            }
        }
        catch (BadImageFormatException)
        {
            // What was read before an instruction the metadata reader cannot decode stays.
        }

        // The generated class's constructor is the compiler's as a whole.
        var compilerWroteAll = inGeneratedClass && method.IsConstructor;
        foreach (var (member, inHandler) in members)
            used.Add(compilerWroteAll || inHandler || IsMachinery(member) ? new CompilerUse(member, shown) : member);
        foreach (var (member, inHandler) in unread)
            used.Add(compilerWroteAll || inHandler ? new CompilerUse(member, shown) : member);
        foreach (var (type, inHandler) in named)
        {
            // A machinery type the code names is one the compiler clears, with everything
            // it is built from.
            var compilerWrote = compilerWroteAll || inHandler || Names(type);
            var types = new NamedTypeCollector();
            type.AcceptVisitor(types);
            used.AddRange(compilerWrote ? types.Found.Select(found => new CompilerUse(found, shown)) : types.Found);
        }

        void Resolve(EntityHandle token, bool inHandler)
        {
            try
            {
                switch (token.Kind)
                {
                    case HandleKind.TypeDefinition or HandleKind.TypeReference or HandleKind.TypeSpecification:
                        if (Decoding.OrNull(module, token, () => module.ResolveType(token, context)) is { } type)
                            named.Add((type, inHandler));
                        break;
                    case HandleKind.FieldDefinition or HandleKind.MethodDefinition
                        or HandleKind.MemberReference or HandleKind.MethodSpecification:
                        if (Decoding.OrNull(module, token, () => module.ResolveEntity(token, context)) is { } member)
                        {
                            if (member is IMethod called && CallRows.RowOf(file.Metadata, token) is { } row)
                                member = calls.Read(module, called, row);
                            members.Add((HolderOrMember(member, module, owner), inHandler));
                            // The method that starts a state machine sets up its builder: through
                            // the field C# keeps it in, or through any field of F#'s state machine,
                            // which keeps it in the data it carries.
                            if (member is IField { Name: BuilderField } builder)
                                AddMachineryOf(builder.DeclaringTypeDefinition, machinery);
                            else if (member is IField { DeclaringTypeDefinition: { } declaring }
                                && classesRead.Add(declaring.FullTypeName) && IsResumable(declaring))
                            {
                                AddMachineryOf(declaring, machinery);
                                shown = true;
                            }
                        }
                        else if (UnreadMember.Of(module, token, context) is { } unreadMember)
                        {
                            unread.Add((unreadMember, inHandler));
                        }
                        break;
                }
            }
            catch (BadImageFormatException)
            {
                // A token the metadata reader cannot decode names nothing.
            }
        }

        // F#'s builder sits in the data its state machine carries, whose definition FSharp.Core
        // holds, so it is told by its shape where it is used, also where FSharp.Core is not loaded.
        bool IsMachinery(IEntity member) => member switch
        {
            IMethod { Name: "GetAwaiter" } awaited when Names(awaited.ReturnType) => true,
            IMember declared => Names(declared.DeclaringType) || (shown && IsBuilder(declared.DeclaringType)),
            _ => false,
        };

        bool IsBuilder(IType type) =>
            NameOf(type) is { } name
            && (builders.TryGetValue(name, out var isBuilder) ? isBuilder : builders[name] = IsMethodBuilder(type));

        bool Names(IType type) => machinery.Count > 0 && NameOf(type) is { } name && machinery.Contains(name);
    }

    /// <summary>The field an async method's generated class keeps its builder in.</summary>
    private const string BuilderField = "<>t__builder";

    /// <summary>
    /// The event whose subscribers <paramref name="member"/> holds, or the property whose value
    /// it holds where that property is not <paramref name="owner"/>, a row of
    /// <paramref name="module"/>, each with the type arguments the code gives the field, or
    /// <paramref name="member"/> itself for anything else.
    /// </summary>
    private static IEntity HolderOrMember(IEntity member, MetadataModule module, EntityHandle owner)
    {
        if (member is not IField field)
            return member;
        IMember holder = CompilerGeneratedFilter.EventOf(field);
        if (holder is null && CompilerGeneratedFilter.PropertyOf(field) is { } property
            && !(property.ParentModule == module && property.MetadataToken == owner))
            holder = property;
        if (holder is null)
            return member;
        return field is SpecializedMember { Substitution: var substitution } ? holder.Specialize(substitution) : holder;
    }

    /// <summary>
    /// Adds the types of the fields <paramref name="generatedClass"/> keeps an async method's
    /// bookkeeping in, by the names the C# compiler gives them: the builder, each awaiter
    /// (<c>&lt;&gt;u__1</c>), and for an async iterator the pending result; for F#'s state
    /// machine, by their shapes (<see cref="AddResumableMachinery"/>). True when the class has a
    /// builder, which only the generated class of an async method and F#'s state machine have.
    /// </summary>
    private static bool AddMachineryOf(ITypeDefinition generatedClass, HashSet<FullTypeName> machinery)
    {
        if (generatedClass is null)
            return false;
        if (IsResumable(generatedClass) && ResumableData(generatedClass) is { } data)
        {
            AddResumableMachinery(generatedClass, data, machinery);
            return true;
        }
        if (generatedClass is not { Name: ['<', ..] })
            return false;

        var hasBuilder = false;
        foreach (var field in generatedClass.Fields)
        {
            var builder = field.Name == BuilderField;
            hasBuilder |= builder;
            if ((builder || field.Name.StartsWith("<>u__", StringComparison.Ordinal)
                    || field.Name == "<>v__promiseOfValueOrEnd")
                && NameOf(field.Type) is { } name)
                machinery.Add(name);
        }
        return hasBuilder;
    }

    /// <summary>The interface F#'s compiled resumable code, such as a <c>task { }</c>, implements.</summary>
    private static readonly FullTypeName ResumableStateMachine =
        new("Microsoft.FSharp.Core.CompilerServices.IResumableStateMachine`1");

    /// <summary>
    /// True for a state machine F# compiled from resumable code: a generated class that implements
    /// <c>IResumableStateMachine&lt;TData&gt;</c>. FSharp.Core's own <c>ResumableStateMachine</c>,
    /// which its fallback for code the compiler could not make a state machine of runs, implements
    /// it as well, and the calls of that fallback are its authors'.
    /// </summary>
    private static bool IsResumable(ITypeDefinition type) =>
        CompilerGeneratedFilter.IsCompilerGenerated(type) && ResumableData(type) is not null;

    /// <summary>
    /// The data an F# state machine carries, the type argument of its
    /// <c>IResumableStateMachine&lt;TData&gt;</c>, such as <c>TaskStateMachineData&lt;T&gt;</c>
    /// for a <c>task { }</c>; null for a type that is no such state machine.
    /// </summary>
    private static IType ResumableData(ITypeDefinition type) =>
        TypeWalker.DirectBases(type)
            .OfType<ParameterizedType>()
            .FirstOrDefault(baseType => baseType.GenericType.GetDefinitionOrUnknown()?.FullTypeName == ResumableStateMachine)
            ?.TypeArguments[0];

    /// <summary>
    /// Adds the machinery of an F# state machine, which F# names by the builder that writes it
    /// rather than by fixed rules, so it is told by its shape: the data the machine carries,
    /// and each field of the machine whose type is an awaiter, one that implements
    /// <c>INotifyCompletion</c>. The machine's other fields hold the values its code captured,
    /// whose types are the author's. The builder the data holds is told where it is used
    /// (<see cref="IsMethodBuilder"/>), since the data's definition lies in FSharp.Core.
    /// </summary>
    private static void AddResumableMachinery(ITypeDefinition stateMachine, IType data, HashSet<FullTypeName> machinery)
    {
        if (NameOf(data) is { } dataName)
            machinery.Add(dataName);
        foreach (var field in stateMachine.Fields)
            if (IsAwaiter(field.Type) && NameOf(field.Type) is { } name)
                machinery.Add(name);
    }

    /// <summary>
    /// True for a builder of an async method: a type that declares
    /// <c>SetStateMachine(IAsyncStateMachine)</c>, as every such builder does.
    /// </summary>
    private static bool IsMethodBuilder(IType type) =>
        type.GetMethods(method => method.Name == "SetStateMachine" && method.Parameters.Count == 1
                && method.Parameters[0].Type.FullName == "System.Runtime.CompilerServices.IAsyncStateMachine",
            GetMemberOptions.IgnoreInheritedMembers)
            .Any();

    /// <summary>True for an awaiter: a type that implements <c>INotifyCompletion</c>.</summary>
    private static bool IsAwaiter(IType type) =>
        Decoding.Walked(type.GetAllBaseTypes()).Any(baseType => baseType.FullName == "System.Runtime.CompilerServices.INotifyCompletion");

    /// <summary>
    /// The instructions, as the range of their offsets, of the handler of the outermost catch in
    /// <paramref name="body"/>, the one whose protected block holds every other; an empty range
    /// where the body has none. In a state machine's <c>MoveNext</c> the C# and the F# compiler
    /// both put the whole body in such a block, whose handler fails the task with the exception,
    /// and the author's own blocks nest inside it.
    /// </summary>
    private static (int Start, int End) OuterHandler(MethodBodyBlock body)
    {
        var outer = body.ExceptionRegions
            .Where(region => region.Kind == ExceptionRegionKind.Catch)
            .OrderByDescending(region => region.TryLength)
            .Select(region => (Found: true, region.HandlerOffset, region.HandlerLength))
            .FirstOrDefault();
        return outer.Found ? (outer.HandlerOffset, outer.HandlerOffset + outer.HandlerLength) : (-1, -1);
    }

    /// <summary>
    /// The name of a named type or of the generic type a constructed type is built from, or
    /// null for any other type.
    /// </summary>
    private static FullTypeName? NameOf(IType type) =>
        ReferenceFormatter.FullTypeNameOf((type as ParameterizedType)?.GenericType ?? type);

    /// <summary>
    /// True for an instruction whose token the scan resolves: one that names a field or a
    /// method, an <c>ldtoken</c>, and those with which C# source names a type.
    /// </summary>
    private static bool NamesASymbol(ILOpCode opCode) =>
        opCode.GetOperandType() is OperandType.Field or OperandType.Method or OperandType.Tok
        || opCode is ILOpCode.Castclass or ILOpCode.Isinst or ILOpCode.Newarr or ILOpCode.Initobj
            or ILOpCode.Sizeof or ILOpCode.Unbox or ILOpCode.Unbox_any;

    /// <summary>
    /// A type the scan's type system could not resolve, as a result: one of an assembly it
    /// could not load, or one the assembly it loaded does not hold. Known by its name alone,
    /// as the members of such a type are.
    /// </summary>
    public sealed class UnresolvedType : ISymbol
    {
        public UnresolvedType(FullTypeName fullName) => FullName = fullName;

        public FullTypeName FullName { get; }

        public string Name => FullName.Name;

        public SymbolKind SymbolKind => SymbolKind.TypeDefinition;
    }

    /// <summary>
    /// A member of another class that the code names through a member reference row whose
    /// signature cannot be decoded (<see cref="Decoding"/>), as a result: known by its class and
    /// its name alone, and written with <c>(?)</c> for a method's parameters, the mark for a part
    /// ILens cannot read, as used_by writes it (<see cref="TypeUsageScanner.ReferencedMember"/>).
    /// The runtime finds no method for such a row, but the code names it, and an answer that left
    /// it out would no longer show every member the code names. A call through a method
    /// specification whose type arguments cannot be decoded names its row's member so as well,
    /// where used_by, which reads the row alone, writes its parameters.
    /// </summary>
    public sealed class UnreadMember : ISymbol
    {
        private UnreadMember(FullTypeName declaringType, string name, bool isMethod)
        {
            DeclaringType = declaringType;
            Name = name;
            IsMethod = isMethod;
        }

        public FullTypeName DeclaringType { get; }

        public string Name { get; }

        public bool IsMethod { get; }

        public SymbolKind SymbolKind => IsMethod ? SymbolKind.Method : SymbolKind.Field;

        /// <summary>
        /// The member the row of a method or field token names, where the row can be read and
        /// its class named; null otherwise, as for a token naming a row the file lacks or a
        /// method the assembly defines.
        /// </summary>
        public static UnreadMember Of(MetadataModule module, EntityHandle token, GenericContext context)
        {
            var metadata = module.MetadataFile.Metadata;
            if ((token.Kind == HandleKind.MemberReference ? (MemberReferenceHandle)token : CallRows.RowOf(metadata, token))
                is not { } row)
                return null;
            try
            {
                var reference = metadata.GetMemberReference(row);
                var parent = reference.Parent;
                FullTypeName? type = parent.Kind is HandleKind.TypeReference or HandleKind.TypeDefinition
                    ? parent.GetFullTypeName(metadata)
                    : parent.Kind == HandleKind.TypeSpecification
                        ? Decoding.OrNull(module, parent, () => module.ResolveType(parent, context))?.GetDefinitionOrUnknown()?.FullTypeName
                        : null;
                return type is { } declaring
                    ? new UnreadMember(declaring, metadata.GetString(reference.Name),
                        reference.GetKind() == MemberReferenceKind.Method)
                    : null;
            }
            catch (BadImageFormatException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// What only the code the compiler wrote into an async method uses, as a result: the
    /// builder's and the awaiters' members and types, and what the catch around a state
    /// machine's body names. Counts as compiler-generated, so an answer lists it only when asked
    /// to, and is printed as the symbol it holds.
    /// </summary>
    public sealed class CompilerUse : ISymbol
    {
        public CompilerUse(ISymbol symbol, bool shownInCode)
        {
            Symbol = symbol;
            ShownInCode = shownInCode;
        }

        public ISymbol Symbol { get; }

        /// <summary>
        /// True where the decompiled code writes the use, as it writes F#'s state machine and the
        /// function that starts it, where it folds C#'s into the await.
        /// </summary>
        public bool ShownInCode { get; }

        public string Name => Symbol.Name;

        public SymbolKind SymbolKind => Symbol.SymbolKind;
    }

    /// <summary>
    /// Collects the named types a type is built from: each type definition, and each type the
    /// type system could not resolve, which ILSpy stands an unknown type in for.
    /// </summary>
    private sealed class NamedTypeCollector : TypeVisitor
    {
        public readonly List<ISymbol> Found = [];

        public override IType VisitTypeDefinition(ITypeDefinition type)
        {
            Found.Add(type);
            return base.VisitTypeDefinition(type);
        }

        public override IType VisitOtherType(IType type)
        {
            if (type is UnknownType unknown)
                Found.Add(new UnresolvedType(unknown.FullTypeName));
            return base.VisitOtherType(type);
        }
    }
}
