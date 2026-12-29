using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace TFM.Nucleus.Analyzers
{
    /// <summary>
    /// The modelling rules a compiler can see (docs/guide/modelling.md): a reference to another
    /// entity is a <c>[LinkedObject]</c>, not a raw <c>Guid</c> (NUC001), and a collection's members
    /// are saved with the object that holds it, not one at a time in a loop (NUC002). It runs only
    /// in a compilation that can see <c>CoreObject</c>, and looks only at the source being built.
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class ModellingAnalyzer : DiagnosticAnalyzer
    {
        public const string RawReferenceId = "NUC001";
        public const string MemberSavedInLoopId = "NUC002";

        private const string Category = "Nucleus.Modelling";
        private const string Guide = "https://git.twofatmonkeys.com/twofatmonkeys/Nucleus/src/branch/master/docs/guide/modelling.md";

        internal static readonly DiagnosticDescriptor RawReference = new(
            RawReferenceId,
            "A reference to an entity is stored as a raw Guid",
            "{0}.{1} keeps a reference to {2} as a raw Guid. Hold it as a [LinkedObject] {2} {3} instead, include it where a listing reads it, and read its ID with GetLinkedID.",
            Category,
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            description: "A reference stored as a raw Guid is read back by hand, one query per row, and is never checked by a foreign key. "
                + "A [LinkedObject] stores the same ID, loads with Include in the listing's own round trip, and gives its ID without a query through GetLinkedID. "
                + "The key of a linked collection ([LinkedBy]) and a column with [ForeignKey] are not reported.",
            helpLinkUri: Guide + "#references");

        internal static readonly DiagnosticDescriptor MemberSavedInLoop = new(
            MemberSavedInLoopId,
            "A collection's members are saved one at a time",
            "{0} saves each member of {1} in a loop. Save the object that holds the collection, once: its members are saved with it, in one transaction.",
            Category,
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            description: "Saving the root saves its child collections at every depth and its linked collections' members, validates them, and commits them together. "
                + "A save per member is a round trip each and a transaction each, so a failure part way leaves some saved and some not.",
            helpLinkUri: Guide + "#saving");

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(RawReference, MemberSavedInLoop);

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(start =>
            {
                var compilation = start.Compilation;
                var coreObject = compilation.GetTypeByMetadataName("TFM.Nucleus.CoreObject");
                if (coreObject is null)
                    return;
                var symbols = new Symbols(
                    coreObject,
                    compilation.GetTypeByMetadataName("System.Guid"),
                    compilation.GetTypeByMetadataName("TFM.Nucleus.Data.DatabaseColumnAttribute"),
                    compilation.GetTypeByMetadataName("TFM.Nucleus.Data.ForeignKeyAttribute"),
                    compilation.GetTypeByMetadataName("TFM.Nucleus.LinkedByAttribute"),
                    compilation.GetTypeByMetadataName("TFM.Nucleus.NucleusChildCollection`2"),
                    compilation.GetTypeByMetadataName("TFM.Nucleus.NucleusLinkedCollection`2"));
                var entities = new Lazy<EntityIndex>(() => EntityIndex.Build(compilation, symbols), LazyThreadSafetyMode.ExecutionAndPublication);
                if (symbols.Guid is not null && symbols.DatabaseColumn is not null)
                    start.RegisterSymbolAction(c => AnalyzeProperty(c, symbols, entities.Value), SymbolKind.Property);
                if (symbols.ChildCollection is not null || symbols.LinkedCollection is not null)
                    start.RegisterOperationAction(c => AnalyzeInvocation(c, symbols), OperationKind.Invocation);
            });
        }

        // ---- NUC001 --------------------------------------------------------------------------------

        private static void AnalyzeProperty(SymbolAnalysisContext context, Symbols symbols, EntityIndex entities)
        {
            var property = (IPropertySymbol)context.Symbol;
            if (property.IsStatic || property.IsIndexer || property.IsOverride || !IsGuid(property.Type, symbols.Guid!))
                return;
            var name = property.Name;
            if (name.Length <= 2 || !(name.EndsWith("ID", StringComparison.Ordinal) || name.EndsWith("Id", StringComparison.Ordinal)))
                return;
            var owner = property.ContainingType;
            if (!DerivesFrom(owner, symbols.CoreObject) || !Has(property, symbols.DatabaseColumn) || Has(property, symbols.ForeignKey) || entities.IsLinkedByKey(owner, name))
                return;
            var stem = name.Substring(0, name.Length - 2);
            var referenced = ReferenceBeside(owner, stem, symbols) ?? entities.Find(stem);
            if (referenced is null)
                return;
            context.ReportDiagnostic(Diagnostic.Create(RawReference, property.Locations[0], owner.Name, name, referenced.Name, stem));
        }

        /// <summary>The entity type of a property named <paramref name="stem"/> on the type, as in a raw Guid kept beside a reference.</summary>
        private static INamedTypeSymbol? ReferenceBeside(INamedTypeSymbol owner, string stem, Symbols symbols)
        {
            for (var type = owner; type is not null; type = type.BaseType)
                foreach (var member in type.GetMembers(stem))
                    if (member is IPropertySymbol { Type: INamedTypeSymbol referenced } && DerivesFrom(referenced, symbols.CoreObject))
                        return referenced;
            return null;
        }

        private static bool IsGuid(ITypeSymbol type, INamedTypeSymbol guid) =>
            SymbolEqualityComparer.Default.Equals(type, guid)
            || (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
                && SymbolEqualityComparer.Default.Equals(nullable.TypeArguments[0], guid));

        // ---- NUC002 --------------------------------------------------------------------------------

        private static void AnalyzeInvocation(OperationAnalysisContext context, Symbols symbols)
        {
            var invocation = (IInvocationOperation)context.Operation;
            if (invocation.TargetMethod.Name is not ("Save" or "SaveAsync"))
                return;
            for (var parent = invocation.Parent; parent is not null; parent = parent.Parent)
            {
                if (parent is IAnonymousFunctionOperation or ILocalFunctionOperation)
                    return;
                if (parent is not IForEachLoopOperation loop || loop.LoopControlVariable is not IVariableDeclaratorOperation { Symbol: { } member })
                    continue;
                var collection = Unwrap(loop.Collection);
                if (!IsMemberCollection(collection.Type, symbols) || !Saves(invocation, member))
                    continue;
                context.ReportDiagnostic(Diagnostic.Create(MemberSavedInLoop, invocation.Syntax.GetLocation(), invocation.TargetMethod.Name, collection.Syntax.ToString()));
                return;
            }
        }

        /// <summary>Whether the call saves the loop's member: on it, or given it.</summary>
        private static bool Saves(IInvocationOperation invocation, ILocalSymbol member)
        {
            if (IsReferenceTo(invocation.Instance, member))
                return true;
            foreach (var argument in invocation.Arguments)
                if (IsReferenceTo(argument.Value, member))
                    return true;
            return false;
        }

        private static bool IsReferenceTo(IOperation? operation, ILocalSymbol local) =>
            operation is not null && Unwrap(operation) is ILocalReferenceOperation reference && SymbolEqualityComparer.Default.Equals(reference.Local, local);

        private static IOperation Unwrap(IOperation operation)
        {
            while (operation is IConversionOperation conversion)
                operation = conversion.Operand;
            return operation;
        }

        private static bool IsMemberCollection(ITypeSymbol? type, Symbols symbols)
        {
            for (var current = type as INamedTypeSymbol; current is not null; current = current.BaseType)
            {
                var definition = current.OriginalDefinition;
                if (SymbolEqualityComparer.Default.Equals(definition, symbols.ChildCollection) || SymbolEqualityComparer.Default.Equals(definition, symbols.LinkedCollection))
                    return true;
            }
            return false;
        }

        // ---- Shared --------------------------------------------------------------------------------

        private static bool DerivesFrom(INamedTypeSymbol? type, INamedTypeSymbol baseType)
        {
            for (var current = type?.BaseType; current is not null; current = current.BaseType)
                if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, baseType))
                    return true;
            return false;
        }

        private static bool Has(ISymbol symbol, INamedTypeSymbol? attribute)
        {
            if (attribute is null)
                return false;
            foreach (var data in symbol.GetAttributes())
                for (var type = data.AttributeClass; type is not null; type = type.BaseType)
                    if (SymbolEqualityComparer.Default.Equals(type, attribute))
                        return true;
            return false;
        }

        private sealed class Symbols(
            INamedTypeSymbol coreObject, INamedTypeSymbol? guid, INamedTypeSymbol? databaseColumn, INamedTypeSymbol? foreignKey,
            INamedTypeSymbol? linkedBy, INamedTypeSymbol? childCollection, INamedTypeSymbol? linkedCollection)
        {
            public INamedTypeSymbol CoreObject { get; } = coreObject;
            public INamedTypeSymbol? Guid { get; } = guid;
            public INamedTypeSymbol? DatabaseColumn { get; } = databaseColumn;
            public INamedTypeSymbol? ForeignKey { get; } = foreignKey;
            public INamedTypeSymbol? LinkedBy { get; } = linkedBy;
            public INamedTypeSymbol? ChildCollection { get; } = childCollection;
            public INamedTypeSymbol? LinkedCollection { get; } = linkedCollection;
        }

        /// <summary>
        /// The entity types the source declares, by name, and the keys its linked collections are
        /// kept by. Built once per compilation, on the first property that needs it.
        /// </summary>
        private sealed class EntityIndex
        {
            private readonly Dictionary<string, INamedTypeSymbol> _byName = new(StringComparer.Ordinal);
            private readonly HashSet<(INamedTypeSymbol Many, string Key)> _keys = new(new KeyComparer());

            public static EntityIndex Build(Compilation compilation, Symbols symbols)
            {
                var index = new EntityIndex();
                var pending = new Stack<INamespaceOrTypeSymbol>();
                pending.Push(compilation.Assembly.GlobalNamespace);
                while (pending.Count > 0)
                {
                    var current = pending.Pop();
                    foreach (var member in current.GetMembers())
                    {
                        if (member is INamespaceSymbol ns)
                            pending.Push(ns);
                        else if (member is INamedTypeSymbol type)
                        {
                            pending.Push(type);
                            index.Add(type, symbols);
                        }
                    }
                }
                return index;
            }

            private void Add(INamedTypeSymbol type, Symbols symbols)
            {
                if (!DerivesFrom(type, symbols.CoreObject))
                    return;
                if (!_byName.ContainsKey(type.Name))
                    _byName[type.Name] = type;
                if (symbols.LinkedBy is null)
                    return;
                foreach (var member in type.GetMembers())
                {
                    if (member is not IPropertySymbol { Type: INamedTypeSymbol { TypeArguments.Length: 2 } collection })
                        continue;
                    foreach (var data in member.GetAttributes())
                        if (SymbolEqualityComparer.Default.Equals(data.AttributeClass, symbols.LinkedBy)
                            && data.ConstructorArguments.Length == 1 && data.ConstructorArguments[0].Value is string key
                            && collection.TypeArguments[0] is INamedTypeSymbol many)
                            _keys.Add((many, key));
                }
            }

            public INamedTypeSymbol? Find(string name) => _byName.TryGetValue(name, out var type) ? type : null;

            /// <summary>Whether the property is the key a linked collection names, on the type or a type it derives from.</summary>
            public bool IsLinkedByKey(INamedTypeSymbol owner, string name)
            {
                for (var type = owner; type is not null; type = type.BaseType)
                    if (_keys.Contains((type.OriginalDefinition, name)))
                        return true;
                return false;
            }

            private sealed class KeyComparer : IEqualityComparer<(INamedTypeSymbol Many, string Key)>
            {
                public bool Equals((INamedTypeSymbol Many, string Key) x, (INamedTypeSymbol Many, string Key) y) =>
                    SymbolEqualityComparer.Default.Equals(x.Many, y.Many) && string.Equals(x.Key, y.Key, StringComparison.Ordinal);

                public int GetHashCode((INamedTypeSymbol Many, string Key) obj) =>
                    (SymbolEqualityComparer.Default.GetHashCode(obj.Many) * 397) ^ StringComparer.Ordinal.GetHashCode(obj.Key);
            }
        }
    }
}
