using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace Stunts
{
    /// <summary>
    /// Default implementation of <see cref="IMethodInvocation"/>.
    /// </summary>
    public sealed partial class MethodInvocation : IEquatable<MethodInvocation>, IMethodInvocation
    {
        static readonly InvokeHandler notImplemented = static (_, call)
            => throw new NotImplementedException(ThisAssembly.Strings.NotImplemented(FormatSignature(call.MethodBase)));

        readonly InvokeHandler? implementation;
        readonly StuntMethod? stuntMethod;
        readonly MethodMetadata metadata;
        readonly MethodInvocation? source;
        Dictionary<string, object>? context;
        HashSet<Type>? skipBehaviors;

        /// <summary>
        /// Initializes the <see cref="MethodInvocation"/> for a method that has no parameters.
        /// </summary>
        /// <param name="target">The target object where the invocation is being performed.</param>
        /// <param name="method">The method being invoked.</param>
        public MethodInvocation(object target, MethodBase method)
            : this(target, method, ArgumentCollection.Empty)
        {
        }

        /// <summary>
        /// Initializes the <see cref="MethodInvocation"/> with the given parameters.
        /// </summary>
        /// <param name="target">The target object where the invocation is being performed.</param>
        /// <param name="method">The method being invoked.</param>
        /// <param name="arguments">The arguments of the method invocation.</param>
        public MethodInvocation(object target, MethodBase method, IArgumentCollection arguments)
        {
            // TODO: validate that arguments length and type match the method info?
            Target = target ?? throw new ArgumentNullException(nameof(target));
            MethodBase = method ?? throw new ArgumentNullException(nameof(method));
            Arguments = arguments ?? throw new ArgumentNullException(nameof(arguments));

            var metadata = MethodMetadata.Get(method);
            this.metadata = metadata;
            ContractType = metadata.ContractType;
            var paramCount = metadata.Parameters.Count;
            if (paramCount != Arguments.Count)
                throw new TargetParameterCountException(ThisAssembly.Strings.MethodArgumentsMismatch(method.Name, paramCount, Arguments.Count));

            implementation = notImplemented;
        }

        /// <summary>
        /// Initializes the <see cref="MethodInvocation"/> with the given parameters.
        /// </summary>
        /// <param name="target">The target object where the invocation is being performed.</param>
        /// <param name="method">The method being invoked.</param>
        /// <param name="implementation">Delegate that invokes the member on a target.</param>
        public MethodInvocation(object target, MethodBase method, InvokeHandler implementation)
            : this(target, method, implementation, ArgumentCollection.Empty)
        {
        }

        /// <summary>
        /// Initializes the <see cref="MethodInvocation"/> with the given parameters.
        /// </summary>
        /// <param name="target">The target object where the invocation is being performed.</param>
        /// <param name="method">The method being invoked.</param>
        /// <param name="implementation">Delegate that invokes the member on a target.</param>
        /// <param name="arguments">The arguments of the method invocation.</param>
        public MethodInvocation(object target, MethodBase method, InvokeHandler implementation, IArgumentCollection arguments)
            : this(target, method, implementation, arguments, true)
        {
        }

        /// <summary>
        /// Initializes the <see cref="MethodInvocation"/> with the given parameters.
        /// </summary>
        /// <param name="target">The target object where the invocation is being performed.</param>
        /// <param name="method">The method being invoked.</param>
        /// <param name="implementation">Delegate that invokes the member on a target.</param>
        /// <param name="arguments">The arguments of the method invocation.</param>
        /// <param name="hasImplementation">Whether <paramref name="implementation"/> runs a member body when the
        /// target is the stunt. Pass <see langword="false"/> for an abstract member or an interface member without
        /// a default implementation, whose <paramref name="implementation"/> only runs the member on other instances.</param>
        public MethodInvocation(object target, MethodBase method, InvokeHandler implementation, IArgumentCollection arguments, bool hasImplementation)
        {
            // TODO: validate that arguments length and type match the method info?
            Target = target ?? throw new ArgumentNullException(nameof(target));
            MethodBase = method ?? throw new ArgumentNullException(nameof(method));
            Arguments = arguments ?? throw new ArgumentNullException(nameof(arguments));

            var metadata = MethodMetadata.Get(method);
            this.metadata = metadata;
            ContractType = metadata.ContractType;
            var paramCount = metadata.Parameters.Count;
            if (paramCount != Arguments.Count)
                throw new TargetParameterCountException(ThisAssembly.Strings.MethodArgumentsMismatch(method.Name, paramCount, Arguments.Count));

            this.implementation = implementation ?? throw new ArgumentNullException(nameof(implementation));
            HasImplementation = hasImplementation;
        }

        internal MethodInvocation(object target, StuntMethod stuntMethod, IArgumentCollection arguments)
        {
            Target = target;
            MethodBase = stuntMethod.Method;
            Arguments = arguments;
            metadata = stuntMethod.Metadata;
            ContractType = metadata.ContractType;
            this.stuntMethod = stuntMethod;
            HasImplementation = stuntMethod.HasImplementation;
        }

        MethodInvocation(MethodInvocation source, IArgumentCollection arguments)
        {
            this.source = source.source ?? source;
            Target = source.Target;
            MethodBase = source.MethodBase;
            metadata = source.metadata;
            ContractType = source.ContractType;
            Arguments = arguments;

            var paramCount = metadata.Parameters.Count;
            if (paramCount != Arguments.Count)
                throw new TargetParameterCountException(ThisAssembly.Strings.MethodArgumentsMismatch(MethodBase.Name, paramCount, Arguments.Count));

            implementation = source.implementation;
            stuntMethod = source.stuntMethod;
            HasImplementation = source.HasImplementation;
        }

        internal MethodMetadata Metadata => metadata;

        /// <inheritdoc />
        public IArgumentCollection Arguments { get; }

        /// <inheritdoc />
        public IDictionary<string, object> Context => (source ?? this).context ??= new Dictionary<string, object>();

        /// <inheritdoc />
        public Type? ContractType { get; }

        /// <inheritdoc />
        public MethodBase MethodBase { get; }

        /// <summary>
        /// Registers the declaring contract when generated code caches a proxy method.
        /// Returns the same method for use by subsequent invocations.
        /// </summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static MethodBase WithContract(MethodBase method, Type contractType)
        {
            if (method == null)
                throw new ArgumentNullException(nameof(method));
            if (contractType == null)
                throw new ArgumentNullException(nameof(contractType));

            if (!method.IsConstructor)
                MethodMetadata.Get(method).ContractType = contractType;
            return method;
        }

        /// <inheritdoc />
        public object Target { get; }

        /// <inheritdoc />
        public ISet<Type> SkipBehaviors => (source ?? this).skipBehaviors ??= new HashSet<Type>();

        internal bool HasSkipBehaviors
        {
            get
            {
                var owner = source ?? this;
                return owner.skipBehaviors != null && owner.skipBehaviors.Count > 0;
            }
        }

        /// <inheritdoc />
        public bool HasImplementation { get; }

        /// <inheritdoc />
        public IMethodReturn CreateExceptionReturn(Exception exception)
            => new MethodReturn(this, exception);

        /// <inheritdoc />
        public IMethodReturn CreateValueReturn(object? returnValue, IArgumentCollection arguments)
        {
            if (arguments is null)
                throw new ArgumentNullException(nameof(arguments), ThisAssembly.Strings.NullArgumentCollection);

            return new MethodReturn(this, returnValue, arguments);
        }

        /// <inheritdoc />
        public IMethodReturn CreateInvokeReturn(IArgumentCollection? arguments = null)
        {
            var call = arguments == null || ReferenceEquals(arguments, Arguments) ? this : new MethodInvocation(this, arguments);
            return stuntMethod != null ? stuntMethod.Invoke(Target, call) : implementation!.Invoke(Target, call);
        }

        /// <summary>
        /// Creates an invocation with other arguments that shares the target, the member body, <see cref="ContractType"/>,
        /// <see cref="HasImplementation"/>, <see cref="Context"/> and <see cref="SkipBehaviors"/> 
        /// with this one, which it leaves unchanged.
        /// </summary>
        internal MethodInvocation WithArguments(IArgumentCollection arguments)
            => new(this, arguments);

        /// <inheritdoc />
        public IMethodReturn Invoke(object target)
        {
            if (target == null)
                throw new ArgumentNullException(nameof(target));

            return stuntMethod != null ? stuntMethod.Invoke(target, this) : implementation!.Invoke(target, this);
        }

        /// <summary>
        /// Formats a member signature without any runtime argument values, for library error messages.
        /// </summary>
        internal static string FormatSignature(MethodBase method)
        {
            var result = new StringBuilder();
            if (method is MethodInfo info)
            {
                if (info.ReturnType != typeof(void))
                    result.Append(info.ReturnType.GetDisplayName()).Append(' ');
                else
                    result.Append("void ");
            }

            var parameters = MethodMetadata.Get(method).Parameters;
            if (method.IsSpecialName)
            {
                if (method.Name.Equals("get_Item", StringComparison.Ordinal))
                {
                    result.Append("this[");
                    AppendParameterSignature(result, parameters, parameters.Count);
                    result.Append(']');
                    return result.ToString();
                }
                if (method.Name.Equals("set_Item", StringComparison.Ordinal))
                {
                    result.Append("this[");
                    AppendParameterSignature(result, parameters, Math.Max(0, parameters.Count - 1));
                    result.Append(']');
                    return result.ToString();
                }
                if (method.Name.StartsWith("get_", StringComparison.Ordinal))
                    return result.Append(method.Name.Substring(4)).ToString();
                if (method.Name.StartsWith("set_", StringComparison.Ordinal))
                    return result.Append(method.Name.Substring(4)).ToString();
                if (method.Name.StartsWith("add_", StringComparison.Ordinal))
                    return result.Append(method.Name.Substring(4)).ToString();
                if (method.Name.StartsWith("remove_", StringComparison.Ordinal))
                    return result.Append(method.Name.Substring(7)).ToString();
            }

            result.Append(method.Name);
            if (method.IsGenericMethod)
            {
                var generic = ((MethodInfo)method).GetGenericMethodDefinition();
                result.Append('<')
                    .Append(string.Join(", ", generic.GetGenericArguments().Select(static t => t.Name)))
                    .Append('>');
            }

            result.Append('(');
            AppendParameterSignature(result, parameters, parameters.Count);
            result.Append(')');
            return result.ToString();
        }

        static void AppendParameterSignature(StringBuilder builder, IReadOnlyList<ParameterInfo> parameters, int count)
        {
            for (var i = 0; i < count; i++)
            {
                if (i > 0)
                    builder.Append(", ");
                var parameter = parameters[i];
                var type = parameter.ParameterType;
                if (type.IsByRef && type.HasElementType)
                {
                    builder.Append(parameter.IsOut ? "out " : parameter.IsIn ? "in " : "ref ");
                    type = type.GetElementType()!;
                }
                builder.Append(type.GetDisplayName());
                if (!string.IsNullOrEmpty(parameter.Name))
                    builder.Append(' ').Append(parameter.Name);
            }
        }

        /// <summary>
        /// Gets a friendly representation of the invocation.
        /// </summary>
        /// <devdoc>
        /// We don't want to optimize code coverage for this since it's a debugger aid only. 
        /// Annotating this method with DebuggerNonUserCode achieves that.
        /// No actual behavior depends on these strings.
        /// </devdoc>
        [ExcludeFromCodeCoverage]
        [DebuggerNonUserCode]
        public override string ToString()
        {
            var result = new StringBuilder();
            if (MethodBase is MethodInfo info)
            {
                if (info.ReturnType != typeof(void))
                    result.Append(info.ReturnType.GetDisplayName()).Append(" ");
                else
                    result.Append("void ");
            }

            var isevent = false;

            if (MethodBase.IsSpecialName)
            {
                if (MethodBase.Name.Equals("get_Item", StringComparison.Ordinal) ||
                    MethodBase.Name.Equals("set_Item", StringComparison.Ordinal))
                {
                    result.Append("this");
                }
                else if (MethodBase.Name.StartsWith("get_", StringComparison.Ordinal))
                {
                    result.Append(MethodBase.Name.Substring(4));
                }
                else if (MethodBase.Name.StartsWith("set_", StringComparison.Ordinal))
                {
                    result.Append(MethodBase.Name.Substring(4));
                    result.Append(" = ").Append(Arguments.GetValue(0)?.ToString() ?? "null");
                }
                else if (MethodBase.Name.StartsWith("add_", StringComparison.Ordinal))
                {
                    isevent = true;
                    result.Append(MethodBase.Name.Substring(4) + " += ");
                }
                else if (MethodBase.Name.StartsWith("remove_", StringComparison.Ordinal))
                {
                    isevent = true;
                    result.Append(MethodBase.Name.Substring(7) + " -= ");
                }
            }
            else
            {
                result.Append(MethodBase.Name);
            }

            if (MethodBase.IsGenericMethod)
            {
                var generic = ((MethodInfo)MethodBase).GetGenericMethodDefinition();
                result
                    .Append("<")
                    .Append(string.Join(", ", generic.GetGenericArguments().Select(TypeName)))
                    .Append(">");
            }

            // TODO: render indexer arguments?
            if (!MethodBase.IsSpecialName)
            {
                return result
                    .Append("(")
                    .Append(Arguments.ToString())
                    .Append(")")
                    .ToString();
            }
            else if (MethodBase.Name == "get_Item" || MethodBase.Name == "set_Item")
            {
                return result
                    .Append("[")
                    .Append(Arguments.ToString())
                    .Append("]")
                    .ToString();
            }
            else if (isevent)
            {
                var handler = Arguments.Count > 0 ? Arguments.GetValue(0) as Delegate : null;
                return result
                    .Append(handler?.GetMethodInfo().Name ?? "null")
                    .ToString();
            }

            return result.ToString();
        }

        [DebuggerNonUserCode]
        [ExcludeFromCodeCoverage]
        string TypeName(Type type) => type.Name;

        #region Equality

        /// <summary>
        /// Tests the current invocation against another for equality, taking into account the target object 
        /// for reference equality, the object equality of both <see cref="MethodBase"/> and the sequence and 
        /// equality for all <see cref="Arguments"/>.
        /// </summary>
        /// <param name="other">The invocation to compare against.</param>
        /// <returns><see langword="true"/> if the invocations are equal, <see langword="false"/> otherwise.</returns>
        public bool Equals(IMethodInvocation? other)
            => other != null && ReferenceEquals(Target, other.Target) && MethodBase.Equals(other.MethodBase) && Arguments.Equals(other.Arguments);

        /// <summary>
        /// Tests the current invocation against another for equality, taking into account the target object 
        /// for reference equality, the object equality of both <see cref="MethodBase"/> and the sequence and 
        /// equality for all <see cref="Arguments"/>.
        /// </summary>
        /// <returns><see langword="true"/> if the invocations are equal, <see langword="false"/> otherwise.</returns>
        public bool Equals(MethodInvocation? other)
            => Equals((IMethodInvocation?)other);

        /// <summary>
        /// Tests the current invocation against another for equality, taking into account the target object 
        /// for reference equality, the object equality of both <see cref="MethodBase"/> and the sequence and 
        /// equality for all <see cref="Arguments"/>.
        /// </summary>
        /// <returns><see langword="true"/> if the invocations are equal, <see langword="false"/> otherwise.</returns>
        public override bool Equals(object? obj)
            => Equals(obj as IMethodInvocation);

        /// <summary>
        /// Gets the hash code for the current invocation, including the <see cref="Target"/>, <see cref="MethodBase"/> 
        /// and <see cref="Arguments"/>.
        /// </summary>
        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(RuntimeHelpers.GetHashCode(Target));
            hash.Add(MethodBase);
            hash.Add(Arguments);
            return hash.ToHashCode();
        }

        #endregion
    }
}
