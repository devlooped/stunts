using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Stunts.CodeAnalysis;
using Stunts.Processors;

namespace Stunts
{
    /// <summary>
    /// Computes the <see cref="StuntCache"/> keys. A key hashes the generator itself, the
    /// compilation-wide inputs the processors read, and the shape of the stunt's types:
    /// their declarations and members, including inherited ones, and the declarations of
    /// the types their signatures and attributes use. Member bodies and unrelated types
    /// are not part of it, so editing them reuses the generated stunts.
    /// </summary>
    sealed class StuntFingerprint
    {
        /// <summary>Format of type names stored in cache entries.</summary>
        public static readonly SymbolDisplayFormat NameFormat = SymbolDisplayFormat.FullyQualifiedFormat
            .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

        const string HexChars = "0123456789abcdef";

        [ThreadStatic]
        static SHA256? threadSha;

        [ThreadStatic]
        static char[]? threadChars;

        [ThreadStatic]
        static byte[]? threadBytes;

        [ThreadStatic]
        static Stack<StringBuilder>? threadBuilders;

        readonly Compilation compilation;
        // Stunts bound on the user compilation, and those bound on its treeless copy (see MetadataScaffold).
        readonly string environment;
        readonly string metadataEnvironment;
        readonly ConcurrentDictionary<ITypeSymbol, string> declarations = new(SymbolEqualityComparer.IncludeNullability);
        readonly ConcurrentDictionary<ITypeSymbol, string> references = new(SymbolEqualityComparer.IncludeNullability);
        readonly ConcurrentDictionary<INamedTypeSymbol, string> attributeClasses = new(SymbolEqualityComparer.Default);
        readonly ConcurrentDictionary<IAssemblySymbol, string> assemblies = new(SymbolEqualityComparer.Default);

        public StuntFingerprint(ProcessorContext context, StuntGenerator generator, IEnumerable<ISyntaxProcessor> processors, NamingConvention naming, bool pretty)
        {
            compilation = context.Compilation;
            var shared = Environment(context, generator, processors, naming, pretty);
            var lookups = Lookups(compilation, out var hasSourceLookup);
            environment = Hash(shared + lookups);
            metadataEnvironment = hasSourceLookup
                ? Hash(shared + Lookups(compilation.RemoveAllSyntaxTrees(), out _))
                : environment;
        }

        /// <summary>
        /// Whether the output of <paramref name="processors"/> is fully described by the fingerprint.
        /// Processors from other assemblies can read anything from the context, unless they are
        /// <see cref="SyntaxOnlyProcessorAttribute"/> and therefore depend only on the syntax
        /// the fingerprint already accounts for.
        /// </summary>
        public static bool Cacheable(IEnumerable<ISyntaxProcessor> processors)
            => processors.All(processor =>
                processor.GetType().Assembly == typeof(StuntGenerator).Assembly ||
                processor.GetType().IsDefined(typeof(SyntaxOnlyProcessorAttribute), inherit: false));

        /// <summary>Folder name for the generator version, shared by every compilation it runs on.</summary>
        public static string Version(StuntGenerator generator, IEnumerable<ISyntaxProcessor> processors)
        {
            var builder = new StringBuilder("5");
            var assemblies = new HashSet<Assembly>
            {
                typeof(StuntGenerator).Assembly,
                typeof(NamingConvention).Assembly,
                typeof(CSharpSyntaxTree).Assembly,
                typeof(Compilation).Assembly,
                generator.GetType().Assembly,
                generator.NamingConvention.GetType().Assembly,
            };
            foreach (var processor in processors)
                assemblies.Add(processor.GetType().Assembly);

            foreach (var assembly in assemblies.OrderBy(assembly => assembly.FullName, StringComparer.Ordinal))
                builder.Append('|').Append(assembly.FullName).Append(':').Append(assembly.ManifestModule.ModuleVersionId.ToString("N"));

            return Hash(builder);
        }

        // The configuration is length-prefixed, so its text cannot be mistaken for the separators.
        static string Describe(ISyntaxProcessor processor) => processor is IConfiguredSyntaxProcessor configured
            ? processor.GetType().FullName + "(" + configured.Configuration.Length.ToString(CultureInfo.InvariantCulture) + ":" + configured.Configuration + ")"
            : processor.GetType().FullName!;

        // The inputs every stunt of a compilation shares: the generator configuration, the
        // language features the processors check, and the target framework.
        static string Environment(ProcessorContext context, StuntGenerator generator, IEnumerable<ISyntaxProcessor> processors, NamingConvention naming, bool pretty)
        {
            var compilation = context.Compilation;
            var builder = new StringBuilder()
                .Append(generator.GetType().FullName).Append('|')
                .Append(generator.GeneratorAttribute.FullName).Append('|')
                .Append(string.Join(",", processors.Select(Describe))).Append('|')
                .Append(naming.GetType().FullName).Append(':').Append(naming.RootNamespace).Append(':')
                .Append(naming.NameSuffix).Append(':').Append(naming.DefaultImplementationPrefix).Append('|')
                .Append(context.Language).Append('|')
                .Append(((CSharpParseOptions)context.ParseOptions).LanguageVersion).Append('|')
                .Append((compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions)?.LanguageVersion).Append('|')
                .Append(RefStructHolders.SupportedByLanguage(context.ParseOptions)).Append('|')
                .Append(compilation.SupportsRuntimeCapability(RuntimeCapability.ByRefLikeGenerics)).Append('|')
                .Append(compilation.Options.NullableContextOptions).Append('|')
                .Append(compilation.Options.MetadataImportOptions).Append('|')
                .Append((compilation.Options as CSharpCompilationOptions)?.AllowUnsafe).Append('|')
                .Append(pretty).Append('|')
                .Append(context.EmbedStunts).Append('|')
                .Append(compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly?.Identity.GetDisplayName()).Append('|');

            return builder.ToString();
        }

        // Optional framework and runtime types whose presence changes the generated code, as
        // seen from the compilation that binds the stunt. A source polyfill is not in the treeless one.
        static string Lookups(Compilation compilation, out bool hasSourceLookup)
        {
            hasSourceLookup = false;
            var builder = new StringBuilder();
            foreach (var name in WellKnownTypes.CompilationLookups)
            {
                var type = compilation.GetTypeByMetadataName(name);
                if (type != null && type.DeclaringSyntaxReferences.Length > 0 &&
                    SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly))
                    hasSourceLookup = true;
                builder.Append(name).Append('=')
                    .Append(type == null ? "-" : compilation.IsSymbolAccessibleWithin(type, compilation.Assembly) + ":" + type.ContainingAssembly?.Identity.GetDisplayName())
                    .Append('|');
            }

            var stream = StreamRegistration.FindDefinition(compilation);
            if (stream != null)
            {
                hasSourceLookup |= stream.DeclaringSyntaxReferences.Length > 0;
                builder.Append("stream=").Append(stream.ContainingAssembly.Identity.GetDisplayName()).Append('|');
            }

            return builder.ToString();
        }

        /// <summary>
        /// The key of the stunt that implements <paramref name="types"/>, in the order given, which
        /// is the order of the base list. <paramref name="metadata"/> stunts bind without user source.
        /// <paramref name="names"/> are the generated names its text uses that collisions can change.
        /// </summary>
        public string Stunt(INamedTypeSymbol[] types, bool metadata, string names)
        {
            var builder = AcquireBuilder();
            try
            {
                builder.Append(metadata ? metadataEnvironment : environment).Append("|stunt|").Append(names);
                for (var i = 0; i < types.Length; i++)
                    builder.Append('|').Append(Declaration(types[i]));

                return Hash(builder);
            }
            finally
            {
                ReleaseBuilder(builder);
            }
        }

        /// <summary>The key of the class <paramref name="name"/> with the default member implementations of <paramref name="type"/>.</summary>
        public string Default(INamedTypeSymbol type, string name)
        {
            var builder = AcquireBuilder();
            try
            {
                builder.Append(environment).Append("|default|").Append(name).Append('|').Append(Declaration(type));
                return Hash(builder);
            }
            finally
            {
                ReleaseBuilder(builder);
            }
        }

        /// <summary>The name of a type in a cache entry.</summary>
        public static string Name(ITypeSymbol type) => type.ToDisplayString(NameFormat);

        // The type with all its members, base types and interfaces.
        string Declaration(ITypeSymbol type)
        {
            if (declarations.TryGetValue(type, out var hash))
                return hash;

            var builder = AcquireBuilder();
            try
            {
                builder.Append(Reference(type));
                if (type is INamedTypeSymbol named)
                {
                    Attributes(builder, named.GetAttributes());
                    TypeParameters(builder, named.TypeParameters);
                    for (var container = named.ContainingType; container != null; container = container.ContainingType)
                    {
                        builder.Append("|in ").Append(Reference(container));
                        TypeParameters(builder, container.TypeParameters);
                    }
                }

                if (type.BaseType != null)
                    builder.Append("|base ").Append(Declaration(type.BaseType));

                if (type is not IArrayTypeSymbol)
                {
                    var ifaces = type.Interfaces;
                    for (var i = 0; i < ifaces.Length; i++)
                        builder.Append("|implements ").Append(Declaration(ifaces[i]));
                }

                var isInterface = type.TypeKind == TypeKind.Interface;
                var typeHasRequired = !isInterface && HasRequiredMemberAttribute(type);
                var members = type.GetMembers();
                for (var i = 0; i < members.Length; i++)
                {
                    var member = members[i];
                    if (member is ITypeSymbol nested)
                    {
                        if (!isInterface && nested.DeclaredAccessibility != Accessibility.Private)
                            builder.Append("\nt ").Append(nested.Name).Append('|').Append((int)nested.DeclaredAccessibility);
                        continue;
                    }

                    if (member is IFieldSymbol field)
                    {
                        if (field.DeclaredAccessibility == Accessibility.Private || (isInterface && field.IsStatic))
                            continue;
                        builder.Append("\nf ").Append(field.Name).Append('|').Append((int)field.DeclaredAccessibility)
                            .Append(Flag(field.IsStatic))
                            .Append(Flag(field.IsRequired || (typeHasRequired && HasRequiredMemberAttribute(field))));
                        continue;
                    }

                    if (member.IsStatic)
                    {
                        if (!isInterface && !member.IsImplicitlyDeclared && member.DeclaredAccessibility != Accessibility.Private)
                        {
                            builder.Append("\ns ");
                            WriteMemberId(builder, member);
                        }
                        continue;
                    }

                    if (member.DeclaredAccessibility == Accessibility.Private)
                    {
                        if (HasExplicitImplementations(member))
                        {
                            builder.Append("\ne ");
                            WriteMemberId(builder, member);
                            WriteExplicitImplementations(builder, member);
                        }
                        continue;
                    }

                    if (!isInterface && !member.IsVirtual && !member.IsAbstract && !member.IsOverride &&
                        member is not IMethodSymbol { MethodKind: MethodKind.Constructor })
                    {
                        builder.Append("\nn ").Append((int)member.DeclaredAccessibility).Append(Flag(member.IsSealed));
                        if (member is IPropertySymbol prop)
                            builder.Append(Flag(prop.IsRequired || (typeHasRequired && HasRequiredMemberAttribute(prop))));
                        builder.Append(' ');
                        WriteMemberId(builder, member);
                        WriteExplicitImplementations(builder, member);
                        continue;
                    }

                    Member(builder.Append('\n'), member);
                }

                hash = Hash(builder);
            }
            finally
            {
                ReleaseBuilder(builder);
            }

            return declarations.GetOrAdd(type, hash);
        }

        // What a signature or attribute that uses the type can observe: its identity, kind,
        // accessibility from this compilation, and its base types and interfaces.
        string Reference(ITypeSymbol type)
        {
            if (references.TryGetValue(type, out var hash))
                return hash;

            var builder = AcquireBuilder();
            try
            {
                WriteTypeId(builder, type, 0);
                builder.Append('|').Append((int)type.TypeKind)
                    .Append('|').Append((int)type.SpecialType)
                    .Append('|').Append((int)type.NullableAnnotation)
                    .Append('|').Append(Flag(type.IsReferenceType)).Append(Flag(type.IsValueType)).Append(Flag(type.IsRefLikeType))
                    .Append(Flag(type.IsReadOnly)).Append(Flag(type.IsUnmanagedType)).Append(Flag(type.IsRecord)).Append(Flag(type.IsTupleType))
                    .Append(Flag(type.IsNativeIntegerType)).Append(Flag(type.IsAnonymousType)).Append(Flag(type.IsStatic))
                    .Append(Flag(type.IsAbstract)).Append(Flag(type.IsSealed)).Append(Flag(type.CanBeReferencedByName))
                    .Append('|').Append(Assembly(type.ContainingAssembly));

                for (ISymbol? current = type; current is INamedTypeSymbol; current = current.ContainingType)
                    builder.Append('|').Append((int)current.DeclaredAccessibility);

                switch (type)
                {
                    case IArrayTypeSymbol array:
                        builder.Append("|array ").Append(array.Rank).Append(Flag(array.IsSZArray)).Append(' ').Append(Reference(array.ElementType));
                        break;
                    case IPointerTypeSymbol pointer:
                        builder.Append("|pointer ").Append(Reference(pointer.PointedAtType));
                        break;
                    case ITypeParameterSymbol parameter:
                        // Constraints can name the parameter itself, so they are display text only.
                        builder.Append("|parameter ").Append(parameter.Ordinal).Append(' ').Append((int)parameter.TypeParameterKind);
                        break;
                    case INamedTypeSymbol named:
                        builder.Append("|arity ").Append(named.Arity).Append(Flag(named.IsGenericType)).Append(Flag(named.IsUnboundGenericType)).Append(Flag(named.IsFileLocal));
                        if (RegistrationWarnings.WarningId(AttributeReplication.ObsoleteAttribute(named)) is string warning)
                            builder.Append("|obsolete ").Append(warning);
                        var typeArgs = named.TypeArguments;
                        for (var i = 0; i < typeArgs.Length; i++)
                            builder.Append("|argument ").Append(Reference(typeArgs[i]));
                        if (named.DelegateInvokeMethod is IMethodSymbol invoke)
                        {
                            builder.Append("|invoke ");
                            WriteMethodSignature(builder, invoke);
                        }
                        if (named.EnumUnderlyingType is INamedTypeSymbol underlying)
                            builder.Append("|enum ").Append((int)underlying.SpecialType);
                        if (named.IsValueType)
                            builder.Append("|vctor ").Append(Flag(HasRequiredMembers(named))).Append(Flag(CanConstructValueType(named, compilation.Assembly)));
                        break;
                }

                for (var current = type.BaseType; current != null; current = current.BaseType)
                {
                    builder.Append("|base ");
                    WriteTypeId(builder, current, 0);
                }

                // Array interfaces (IList<T>, IEnumerable<T>, ...) are fixed by Rank, IsSZArray,
                // ElementType, and corlib, and Roslyn synthesizes them with inconsistent element
                // nullability between PE-decoded arrays (oblivious) and generically substituted T[] arrays.
                if (type is not IArrayTypeSymbol)
                {
                    var allInterfaces = type.AllInterfaces;
                    for (var i = 0; i < allInterfaces.Length; i++)
                    {
                        builder.Append("|interface ");
                        WriteTypeId(builder, allInterfaces[i], 0);
                    }
                }

                hash = Hash(builder);
            }
            finally
            {
                ReleaseBuilder(builder);
            }

            return references.GetOrAdd(type, hash);
        }

        void Member(StringBuilder builder, ISymbol member)
        {
            builder.Append((int)member.Kind).Append(' ').Append(member.Name).Append(' ').Append(member.MetadataName)
                .Append('|').Append((int)member.DeclaredAccessibility)
                .Append('|').Append(Flag(member.IsStatic)).Append(Flag(member.IsAbstract)).Append(Flag(member.IsVirtual))
                .Append(Flag(member.IsOverride)).Append(Flag(member.IsSealed)).Append(Flag(member.IsExtern))
                .Append(Flag(member.IsImplicitlyDeclared)).Append(Flag(member.CanBeReferencedByName))
                .Append('|').Append(Assembly(member.ContainingAssembly));
            Attributes(builder, member.GetAttributes());

            switch (member)
            {
                case IMethodSymbol method:
                    builder.Append("|method ").Append((int)method.MethodKind).Append(' ').Append((int)method.RefKind)
                        .Append(Flag(method.IsReadOnly)).Append(Flag(method.IsInitOnly)).Append(Flag(method.IsVararg))
                        .Append(Flag(method.IsGenericMethod)).Append(Flag(method.ReturnsVoid)).Append(' ')
                        .Append(Reference(method.ReturnType));
                    Attributes(builder.Append("|return"), method.GetReturnTypeAttributes());
                    TypeParameters(builder, method.TypeParameters);
                    Parameters(builder, method.Parameters);
                    var explicitMethods = method.ExplicitInterfaceImplementations;
                    for (var i = 0; i < explicitMethods.Length; i++)
                    {
                        builder.Append("|explicit ");
                        WriteMemberId(builder, explicitMethods[i]);
                    }
                    if (method.OverriddenMethod is IMethodSymbol overridden)
                    {
                        builder.Append("|overrides ");
                        WriteMemberId(builder, overridden);
                    }
                    break;
                case IPropertySymbol property:
                    builder.Append("|property ").Append((int)property.RefKind).Append(Flag(property.IsIndexer))
                        .Append(Flag(property.IsRequired)).Append(Flag(property.IsReadOnly)).Append(Flag(property.IsWriteOnly))
                        .Append(Flag(property.IsWithEvents))
                        .Append(':').Append(property.GetMethod != null ? (int)property.GetMethod.DeclaredAccessibility : -1)
                        .Append(':').Append(property.SetMethod != null ? (int)property.SetMethod.DeclaredAccessibility : -1)
                        .Append(Flag(property.SetMethod?.IsInitOnly ?? false))
                        .Append(' ').Append(Reference(property.Type));
                    Parameters(builder, property.Parameters);
                    var explicitProps = property.ExplicitInterfaceImplementations;
                    for (var i = 0; i < explicitProps.Length; i++)
                    {
                        builder.Append("|explicit ");
                        WriteMemberId(builder, explicitProps[i]);
                    }
                    if (property.OverriddenProperty is IPropertySymbol overriddenProperty)
                    {
                        builder.Append("|overrides ");
                        WriteMemberId(builder, overriddenProperty);
                    }
                    break;
                case IEventSymbol @event:
                    builder.Append("|event ").Append(Reference(@event.Type));
                    var explicitEvents = @event.ExplicitInterfaceImplementations;
                    for (var i = 0; i < explicitEvents.Length; i++)
                    {
                        builder.Append("|explicit ");
                        WriteMemberId(builder, explicitEvents[i]);
                    }
                    if (@event.OverriddenEvent is IEventSymbol overriddenEvent)
                    {
                        builder.Append("|overrides ");
                        WriteMemberId(builder, overriddenEvent);
                    }
                    break;
                case IFieldSymbol field:
                    builder.Append("|field ").Append(Flag(field.IsConst)).Append(Flag(field.IsReadOnly)).Append(Flag(field.IsVolatile))
                        .Append(Flag(field.IsRequired)).Append(Flag(field.IsFixedSizeBuffer)).Append(' ')
                        .Append((int)field.RefKind).Append(' ').Append(Reference(field.Type));
                    if (field.HasConstantValue)
                        builder.Append("|value ").Append(Constant(field.ConstantValue));
                    break;
            }
        }

        void Parameters(StringBuilder builder, ImmutableArray<IParameterSymbol> parameters)
        {
            for (var i = 0; i < parameters.Length; i++)
            {
                var parameter = parameters[i];
                builder.Append("|parameter ").Append(parameter.Name).Append(' ').Append((int)parameter.RefKind).Append(' ')
                    .Append((int)parameter.ScopedKind).Append(Flag(parameter.IsParams)).Append(Flag(parameter.IsOptional))
                    .Append(Flag(parameter.IsThis)).Append(Flag(parameter.IsDiscard)).Append(' ')
                    .Append(Reference(parameter.Type));
                if (parameter.HasExplicitDefaultValue)
                    builder.Append(" = ").Append(Constant(parameter.ExplicitDefaultValue));
                Attributes(builder, parameter.GetAttributes());
            }
        }

        void TypeParameters(StringBuilder builder, ImmutableArray<ITypeParameterSymbol> parameters)
        {
            for (var i = 0; i < parameters.Length; i++)
            {
                var parameter = parameters[i];
                builder.Append("|typeparameter ").Append(parameter.Name).Append(' ').Append((int)parameter.Variance).Append(' ')
                    .Append(Flag(parameter.HasReferenceTypeConstraint)).Append(Flag(parameter.HasValueTypeConstraint))
                    .Append(Flag(parameter.HasUnmanagedTypeConstraint)).Append(Flag(parameter.HasNotNullConstraint))
                    .Append(Flag(parameter.HasConstructorConstraint)).Append(Flag(parameter.AllowsRefLikeType))
                    .Append(' ').Append((int)parameter.ReferenceTypeConstraintNullableAnnotation);
                var constraints = parameter.ConstraintTypes;
                for (var c = 0; c < constraints.Length; c++)
                {
                    builder.Append(" : ");
                    WriteTypeId(builder, constraints[c], 0);
                }
                Attributes(builder, parameter.GetAttributes());
            }
        }

        void Attributes(StringBuilder builder, ImmutableArray<AttributeData> attributes)
        {
            for (var i = 0; i < attributes.Length; i++)
            {
                var attribute = attributes[i];
                builder.Append("|[");
                var type = attribute.AttributeClass;
                if (type != null)
                    builder.Append(AttributeClass(type));
                if (attribute.AttributeConstructor is IMethodSymbol constructor)
                {
                    builder.Append(' ');
                    WriteMethodSignature(builder, constructor);
                    builder.Append(' ').Append(Assembly(constructor.ContainingAssembly));
                }
                var ctorArgs = attribute.ConstructorArguments;
                for (var a = 0; a < ctorArgs.Length; a++)
                    Argument(builder.Append(' '), ctorArgs[a]);
                var namedArgs = attribute.NamedArguments;
                for (var a = 0; a < namedArgs.Length; a++)
                {
                    var argument = namedArgs[a];
                    Argument(builder.Append(' ').Append(argument.Key).Append('='), argument.Value);
                    // Replication checks the named member is settable from the stunt.
                    for (var current = type; current != null; current = current.BaseType)
                    {
                        var found = current.GetMembers(argument.Key);
                        if (found.Length > 0)
                        {
                            var member = found[0];
                            builder.Append(':').Append((int)member.DeclaredAccessibility).Append(':')
                                .Append(member is IPropertySymbol { SetMethod: IMethodSymbol setter } ? (int)setter.DeclaredAccessibility : -1).Append(':')
                                .Append(Assembly(member.ContainingAssembly));
                            break;
                        }
                    }
                }
                builder.Append(']');
            }
        }

        // Replication reads the AttributeUsage of the class and of its bases.
        string AttributeClass(INamedTypeSymbol type)
        {
            type = (INamedTypeSymbol)type.WithNullableAnnotation(NullableAnnotation.None);
            if (attributeClasses.TryGetValue(type, out var hash))
                return hash;

            var builder = AcquireBuilder();
            try
            {
                builder.Append(Reference(type));
                for (var current = type; current != null; current = current.BaseType)
                {
                    var attrs = current.GetAttributes();
                    for (var i = 0; i < attrs.Length; i++)
                    {
                        var usage = attrs[i];
                        if (usage.AttributeClass is { Name: "AttributeUsageAttribute", ContainingType: null } usageClass &&
                            usageClass.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true })
                        {
                            builder.Append("|usage ");
                            WriteTypeId(builder, current, 0);
                            var ctorArgs = usage.ConstructorArguments;
                            for (var a = 0; a < ctorArgs.Length; a++)
                                Argument(builder.Append(' '), ctorArgs[a]);
                            var namedArgs = usage.NamedArguments;
                            for (var a = 0; a < namedArgs.Length; a++)
                                Argument(builder.Append(' ').Append(namedArgs[a].Key).Append('='), namedArgs[a].Value);
                        }
                    }
                }

                hash = Hash(builder);
            }
            finally
            {
                ReleaseBuilder(builder);
            }

            return attributeClasses.GetOrAdd(type, hash);
        }

        void Argument(StringBuilder builder, TypedConstant argument)
        {
            if (argument.Kind == TypedConstantKind.Error)
            {
                builder.Append("error");
                return;
            }

            if (argument.Kind == TypedConstantKind.Array)
            {
                builder.Append(argument.IsNull ? "null" : "{");
                if (!argument.IsNull)
                {
                    var values = argument.Values;
                    for (var i = 0; i < values.Length; i++)
                        Argument(builder.Append(' '), values[i]);
                    builder.Append('}');
                }
            }
            else if (argument.Kind == TypedConstantKind.Type)
            {
                if (argument.Value is ITypeSymbol value)
                {
                    builder.Append("typeof(");
                    WriteTypeId(builder, value, 0);
                    builder.Append(") ").Append(Reference(value));
                }
                else
                {
                    builder.Append("null");
                }
            }
            else
            {
                builder.Append(Constant(argument.Value));
            }

            if (argument.Type != null)
            {
                builder.Append(':');
                WriteTypeId(builder, argument.Type, 0);
            }
        }

        // Only what accessibility checks observe: the same type is internal to one project and
        // visible to a friend. Names and versions are left out, so a rebuilt or renamed
        // assembly keeps its entries.
        string Assembly(IAssemblySymbol? assembly)
        {
            if (assembly == null)
                return "-";

            // Processors bind in compilations derived from this one, with their own assembly symbols.
            return assemblies.GetOrAdd(assembly, assembly =>
                assembly.Identity.Equals(compilation.Assembly.Identity) ? "self" :
                assembly.GivesAccessTo(compilation.Assembly) ? "friend" : "other");
        }

        static void WriteNamespace(StringBuilder builder, INamespaceSymbol? ns)
        {
            if (ns == null || ns.IsGlobalNamespace)
                return;
            if (ns.ContainingNamespace is { IsGlobalNamespace: false } parent)
            {
                WriteNamespace(builder, parent);
                builder.Append('.');
            }
            builder.Append(ns.Name);
        }

        static void WriteTypeId(StringBuilder builder, ITypeSymbol type, int depth)
        {
            if (depth > 16)
            {
                builder.Append(type.MetadataName);
                return;
            }

            switch (type)
            {
                case INamedTypeSymbol named:
                    if (named.ContainingType != null)
                    {
                        WriteTypeId(builder, named.ContainingType, depth + 1);
                        builder.Append('+');
                    }
                    else if (named.ContainingNamespace is { IsGlobalNamespace: false } ns)
                    {
                        WriteNamespace(builder, ns);
                        builder.Append('.');
                    }

                    builder.Append(named.MetadataName);
                    if (named.IsTupleType)
                    {
                        var elements = named.TupleElements;
                        builder.Append('(');
                        for (var i = 0; i < elements.Length; i++)
                        {
                            if (i > 0)
                                builder.Append(',');
                            WriteTypeId(builder, elements[i].Type, depth + 1);
                            if (elements[i].Name != elements[i].CorrespondingTupleField?.Name)
                                builder.Append(' ').Append(elements[i].Name);
                        }
                        builder.Append(')');
                    }
                    else if (named.TypeArguments.Length > 0)
                    {
                        builder.Append('<');
                        var args = named.TypeArguments;
                        for (var i = 0; i < args.Length; i++)
                        {
                            if (i > 0)
                                builder.Append(',');
                            WriteTypeId(builder, args[i], depth + 1);
                        }
                        builder.Append('>');
                    }
                    break;

                case IArrayTypeSymbol array:
                    WriteTypeId(builder, array.ElementType, depth + 1);
                    builder.Append('[');
                    if (array.Rank > 1)
                        builder.Append(',', array.Rank - 1);
                    builder.Append(']');
                    break;

                case IPointerTypeSymbol pointer:
                    WriteTypeId(builder, pointer.PointedAtType, depth + 1);
                    builder.Append('*');
                    break;

                case ITypeParameterSymbol tp:
                    builder.Append(tp.Name).Append('#').Append(tp.Ordinal);
                    break;

                case IDynamicTypeSymbol:
                    builder.Append("dynamic");
                    break;

                case IFunctionPointerTypeSymbol fn:
                    builder.Append("delegate*(");
                    WriteMethodSignature(builder, fn.Signature);
                    builder.Append(')');
                    break;

                default:
                    builder.Append(type.Name);
                    break;
            }

            if (type.NullableAnnotation == NullableAnnotation.Annotated)
                builder.Append('?');
            else if (type.NullableAnnotation == NullableAnnotation.NotAnnotated)
                builder.Append('!');
        }

        static void WriteMethodSignature(StringBuilder builder, IMethodSymbol method)
        {
            builder.Append((int)method.DeclaredAccessibility).Append(':').Append((int)method.RefKind).Append(':');
            WriteTypeId(builder, method.ReturnType, 0);
            builder.Append(' ').Append(method.Name).Append('`').Append(method.Arity).Append('(');
            var parameters = method.Parameters;
            for (var i = 0; i < parameters.Length; i++)
            {
                if (i > 0)
                    builder.Append(',');
                var p = parameters[i];
                builder.Append((int)p.RefKind).Append(':');
                WriteTypeId(builder, p.Type, 0);
                builder.Append(' ').Append(p.Name);
                if (p.HasExplicitDefaultValue)
                    builder.Append('=').Append(Constant(p.ExplicitDefaultValue));
            }
            builder.Append(')');
        }

        static void WriteMemberId(StringBuilder builder, ISymbol member)
        {
            if (member.ContainingType != null)
            {
                WriteTypeId(builder, member.ContainingType, 0);
                builder.Append('.');
            }

            switch (member)
            {
                case IMethodSymbol method:
                    WriteMethodSignature(builder, method);
                    break;
                case IPropertySymbol property:
                    WriteTypeId(builder, property.Type, 0);
                    builder.Append(' ').Append(property.MetadataName).Append('[');
                    var p = property.Parameters;
                    for (var i = 0; i < p.Length; i++)
                    {
                        if (i > 0)
                            builder.Append(',');
                        WriteTypeId(builder, p[i].Type, 0);
                    }
                    builder.Append(']');
                    break;
                default:
                    builder.Append(member.MetadataName);
                    break;
            }
        }

        internal static bool CanConstructValueType(INamedTypeSymbol type, IAssemblySymbol consumingAssembly)
        {
            if (!type.IsValueType || type.IsTupleType || type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
                return false;
            if (type.TypeKind == TypeKind.Enum)
                return true;

            IMethodSymbol? parameterless = null;
            var ctors = type.InstanceConstructors;
            for (var i = 0; i < ctors.Length; i++)
            {
                if (!ctors[i].IsStatic && ctors[i].Parameters.Length == 0)
                {
                    parameterless = ctors[i];
                    break;
                }
            }
            if (parameterless == null)
                return false;

            var accessible = parameterless.DeclaredAccessibility switch
            {
                Accessibility.Public => true,
                Accessibility.Internal or Accessibility.ProtectedOrInternal =>
                    SymbolEqualityComparer.Default.Equals(parameterless.ContainingAssembly, consumingAssembly) ||
                    parameterless.ContainingAssembly.GivesAccessTo(consumingAssembly),
                _ => false,
            };
            if (!accessible)
                return false;

            if (HasRequiredMembers(type) && !HasSetsRequiredMembersAttribute(parameterless))
                return false;

            return true;
        }

        static bool HasRequiredMembers(INamedTypeSymbol type)
        {
            if (HasRequiredMemberAttribute(type))
                return true;

            var members = type.GetMembers();
            for (var i = 0; i < members.Length; i++)
            {
                if (members[i] is IFieldSymbol { IsStatic: false, IsRequired: true } or
                    IPropertySymbol { IsStatic: false, IsRequired: true })
                    return true;
            }

            return false;
        }

        static bool HasSetsRequiredMembersAttribute(IMethodSymbol method)
        {
            var attrs = method.GetAttributes();
            for (var i = 0; i < attrs.Length; i++)
            {
                if (attrs[i].AttributeClass is { Name: "SetsRequiredMembersAttribute", ContainingType: null } type &&
                    type.ContainingNamespace is { Name: "CodeAnalysis" } ns &&
                    ns.ContainingNamespace is { Name: "Diagnostics" } mid &&
                    mid.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true })
                    return true;
            }

            return false;
        }

        static bool HasRequiredMemberAttribute(ISymbol symbol)
        {
            var attrs = symbol.GetAttributes();
            for (var i = 0; i < attrs.Length; i++)
            {
                if (attrs[i].AttributeClass is { Name: "RequiredMemberAttribute", ContainingType: null } type &&
                    type.ContainingNamespace is { Name: "CompilerServices" } ns &&
                    ns.ContainingNamespace is { Name: "Runtime" } mid &&
                    mid.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true })
                    return true;
            }

            return false;
        }

        static bool HasExplicitImplementations(ISymbol member) => member switch
        {
            IMethodSymbol m => m.ExplicitInterfaceImplementations.Length > 0,
            IPropertySymbol p => p.ExplicitInterfaceImplementations.Length > 0,
            IEventSymbol e => e.ExplicitInterfaceImplementations.Length > 0,
            _ => false,
        };

        static void WriteExplicitImplementations(StringBuilder builder, ISymbol member)
        {
            switch (member)
            {
                case IMethodSymbol m:
                    for (var i = 0; i < m.ExplicitInterfaceImplementations.Length; i++)
                    {
                        builder.Append("|explicit ");
                        WriteMemberId(builder, m.ExplicitInterfaceImplementations[i]);
                    }
                    break;
                case IPropertySymbol p:
                    for (var i = 0; i < p.ExplicitInterfaceImplementations.Length; i++)
                    {
                        builder.Append("|explicit ");
                        WriteMemberId(builder, p.ExplicitInterfaceImplementations[i]);
                    }
                    break;
                case IEventSymbol e:
                    for (var i = 0; i < e.ExplicitInterfaceImplementations.Length; i++)
                    {
                        builder.Append("|explicit ");
                        WriteMemberId(builder, e.ExplicitInterfaceImplementations[i]);
                    }
                    break;
            }
        }

        static string Constant(object? value) => value switch
        {
            null => "null",
            string text => SymbolDisplay.FormatLiteral(text, true),
            char character => SymbolDisplay.FormatLiteral(character, true),
            IFormattable formattable => value.GetType().Name + ":" + formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.GetType().Name + ":" + value,
        };

        static char Flag(bool value) => value ? '1' : '0';

        static StringBuilder AcquireBuilder()
        {
            var pool = threadBuilders;
            if (pool != null && pool.Count > 0)
            {
                var sb = pool.Pop();
                sb.Clear();
                return sb;
            }

            return new StringBuilder(512);
        }

        static void ReleaseBuilder(StringBuilder sb)
        {
            if (sb.Capacity > 65536)
                return;

            var pool = threadBuilders ??= new Stack<StringBuilder>(8);
            if (pool.Count < 8)
            {
                sb.Clear();
                pool.Push(sb);
            }
        }

        static string Hash(string value)
        {
            var sha = threadSha ??= SHA256.Create();
            var maxBytes = Encoding.UTF8.GetMaxByteCount(value.Length);
            var buffer = threadBytes;
            if (buffer == null || buffer.Length < maxBytes)
            {
                buffer = new byte[Math.Max(maxBytes, 4096)];
                if (buffer.Length <= 262144)
                    threadBytes = buffer;
            }

            var byteCount = Encoding.UTF8.GetBytes(value, 0, value.Length, buffer, 0);
            var digest = sha.ComputeHash(buffer, 0, byteCount);
            return FormatHex20(digest);
        }

        static string Hash(StringBuilder builder)
        {
            var length = builder.Length;
            var chars = threadChars;
            if (chars == null || chars.Length < length)
            {
                chars = new char[Math.Max(length, 2048)];
                if (chars.Length <= 131072)
                    threadChars = chars;
            }

            builder.CopyTo(0, chars, 0, length);

            var maxBytes = Encoding.UTF8.GetMaxByteCount(length);
            var buffer = threadBytes;
            if (buffer == null || buffer.Length < maxBytes)
            {
                buffer = new byte[Math.Max(maxBytes, 4096)];
                if (buffer.Length <= 262144)
                    threadBytes = buffer;
            }

            var byteCount = Encoding.UTF8.GetBytes(chars, 0, length, buffer, 0);
            var sha = threadSha ??= SHA256.Create();
            var digest = sha.ComputeHash(buffer, 0, byteCount);
            return FormatHex20(digest);
        }

        static string FormatHex20(byte[] digest)
        {
            var hex = new char[40];
            for (var i = 0; i < 20; i++)
            {
                var b = digest[i];
                hex[i * 2] = HexChars[b >> 4];
                hex[i * 2 + 1] = HexChars[b & 0x0F];
            }

            return new string(hex);
        }
    }
}
