using System;
using System.Reflection;

namespace Stunts
{
    /// <summary>
    /// A <see cref="IStuntBehavior"/> that returns default values from an 
    /// invocation, both for the method return type as well as any out/ref 
    /// parameters.
    /// </summary>
    public sealed class DefaultValueBehavior : IStuntBehavior
    {
        DefaultValueProvider provider;

        /// <summary>
        /// Initializes the behavior with a default <see cref="DefaultValueProvider"/>.
        /// </summary>
        public DefaultValueBehavior()
            : this(new DefaultValueProvider()) { }

        /// <summary>
        /// Initializes the behavior with a specific <see cref="DefaultValueProvider"/>.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="provider"/> is <see langword="null"/>.</exception>
        public DefaultValueBehavior(DefaultValueProvider provider)
            => this.provider = provider ?? throw new ArgumentNullException(nameof(provider));

        /// <summary>
        /// Gets or sets the provider of default values for the behavior.
        /// </summary>
        /// <exception cref="ArgumentNullException">The value set is <see langword="null"/>.</exception>
        public DefaultValueProvider Provider
        {
            get => provider;
            set => provider = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>
        /// Always returns <see langword="true" />
        /// </summary>
        public bool AppliesTo(IMethodInvocation invocation) => true;

        /// <summary>
        /// Fills in the ref, out and return values with the defaults determined 
        /// by the <see cref="DefaultValueProvider"/> utility class.
        /// </summary>
        public IMethodReturn Execute(IMethodInvocation invocation, ExecuteHandler next)
        {
            var returnValue = invocation.MethodBase is MethodInfo info && info.ReturnType != typeof(void)
                ? Provider.GetDefault(info.ReturnType)
                : default;

            var meta = MethodMetadata.Get(invocation.MethodBase);
            if (!meta.HasOut)
                return invocation.CreateValueReturn(returnValue, invocation.Arguments);

            var count = invocation.Arguments.Count;
            var values = new Argument?[count];
            for (var i = 0; i < count; i++)
            {
                var arg = invocation.Arguments[i];
                // Only provide default values for out parameters.
                // NOTE: does not touch ByRef values.
                values[i] = arg.Parameter.IsOut
                    ? arg.WithRawValue(Provider.GetDefault(arg.Parameter.ParameterType))
                    : arg;
            }

            return invocation.CreateValueReturn(returnValue, new ArgumentCollection(meta.Parameters, values));
        }
    }
}