using System;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Security.Permissions;
using Castle.DynamicProxy;
using Castle.DynamicProxy.Generators;

namespace Stunts
{
    /// <summary>
    /// Provides a <see cref="IStuntFactory"/> that creates types at run-time using Castle DynamicProxy.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public class DynamicStuntFactory : IStuntFactory
    {
        static readonly ProxyGenerator generator;
        static readonly ProxyGenerationOptions options;

        static DynamicStuntFactory()
        {
            AttributesToAvoidReplicating.Add<SecurityPermissionAttribute>();
            AttributesToAvoidReplicating.Add<System.Runtime.InteropServices.MarshalAsAttribute>();
            AttributesToAvoidReplicating.Add<System.Runtime.InteropServices.TypeIdentifierAttribute>();

            options = new ProxyGenerationOptions { Hook = new ObjectMethodsHook() };
#if DEBUG
            // This allows invoking generator.ProxyBuilder.ModuleScope.SaveAssembly() for troubleshooting.
            generator = new ProxyGenerator(new DefaultProxyBuilder(new ModuleScope(true)));
#else
            generator = new ProxyGenerator();
#endif
        }

        /// <inheritdoc />
        public object CreateStunt(Assembly assembly, Type baseType, Type[] implementedInterfaces, object?[] constructorArguments)
        {
            // The interceptor reports abstract members (interface members included) as having no body.
            if (baseType.IsInterface)
            {
                var fixedInterfaces = new Type[implementedInterfaces.Length + 1];
                fixedInterfaces[0] = baseType;
                implementedInterfaces.CopyTo(fixedInterfaces, 1);
                implementedInterfaces = fixedInterfaces;
                baseType = typeof(object);
            }

            if (!implementedInterfaces.Contains(typeof(IStunt)))
            {
                var fixedInterfaces = new Type[implementedInterfaces.Length + 1];
                fixedInterfaces[0] = typeof(IStunt);
                implementedInterfaces.CopyTo(fixedInterfaces, 1);
                implementedInterfaces = fixedInterfaces;
            }

            if (baseType.BaseType == typeof(MulticastDelegate))
            {
                var mixinOptions = new ProxyGenerationOptions();
                var implementation = constructorArguments.Length == 1 ? constructorArguments[0] as Delegate : null;
                if (implementation != null)
                    mixinOptions.AddDelegateMixin(implementation);
                else
                    mixinOptions.AddDelegateTypeMixin(baseType);
                var invoke = baseType.GetMethod("Invoke");
                var proxy = CreatePipeline(CreateProxy(typeof(object), implementedInterfaces, Array.Empty<object>(), mixinOptions, () => new DynamicStuntInterceptor(
                    implementation == null, invoke, generator.ProxyBuilder.CreateClassProxyType(typeof(object), implementedInterfaces, mixinOptions))));
                return Delegate.CreateDelegate(baseType, proxy, proxy.GetType().GetMethod("Invoke"));
            }
            else
            {
                return CreatePipeline(CreateProxy(baseType, implementedInterfaces, constructorArguments!, options, () => new DynamicStuntInterceptor(
                    notImplemented: false, proxyType: generator.ProxyBuilder.CreateClassProxyType(baseType, implementedInterfaces, options))));
            }
        }

        // The default interceptor creates the pipeline before the proxy is constructed. An interceptor that
        // a derived CreateProxy supplies creates it on its first call, which the IStunt.Behaviors getter is:
        // calling it here does so while the BehaviorPipelineFactory of the caller is current (StuntBuilder
        // and StuntReference set an ambient one).
        static object CreatePipeline(object proxy)
        {
            _ = ((IStunt)proxy).Behaviors;
            return proxy;
        }

        /// <summary>
        /// Creates the proxy with the <see cref="Generator"/>, using the given default interceptor to implement its behavior.
        /// </summary>
        protected virtual object CreateProxy(Type baseType, Type[] implementedInterfaces, object[] constructorArguments, ProxyGenerationOptions options, Func<IInterceptor> getDefaultInterceptor)
            // TODO: bring the approach from https://github.com/moq/moq4/commit/806e9919eab9c1f3879b9e9bda895fa76ecf9d92 for performance.
            => generator.CreateClassProxy(baseType, implementedInterfaces, options, constructorArguments, getDefaultInterceptor());

        /// <summary>
        /// The <see cref="ProxyGenerator"/> used to create proxy types.
        /// </summary>
        protected ProxyGenerator Generator => generator;
    }
}
