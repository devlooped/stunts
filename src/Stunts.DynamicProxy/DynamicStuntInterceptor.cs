using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using Castle.DynamicProxy;

namespace Stunts
{
    class DynamicStuntInterceptor : IInterceptor, IStunt // Implemented to detect breaking changes in Stunt
    {
        static readonly MethodInfo expressionFactory = typeof(DynamicStuntInterceptor).GetMethod(nameof(CreatePipeline), BindingFlags.Static | BindingFlags.NonPublic);
        static readonly ConcurrentDictionary<Type, Func<BehaviorPipeline>> createPipelineFactories = new();
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MethodBase, ParameterInfo[]> parameterCache = new();

        // A delegate stunt without an implementation: its Invoke is not abstract but has no body.
        readonly bool notImplemented;
        readonly MethodInfo? forwardedMethod;
        BehaviorPipeline? pipeline;

        internal DynamicStuntInterceptor(bool notImplemented, MethodInfo? forwardedMethod = null, Type? proxyType = null)
        {
            this.notImplemented = notImplemented;
            this.forwardedMethod = forwardedMethod;
            // The interceptor is created before the proxy, so the base constructor already runs with
            // the pipeline of the factory current now, as a compiled stunt's constructor does.
            if (proxyType != null)
                pipeline = CreatePipelineFor(proxyType);
        }

        public IList<IStuntBehavior> Behaviors => Volatile.Read(ref pipeline)!.Behaviors;

        public virtual void Intercept(IInvocation invocation)
        {
            var current = Volatile.Read(ref pipeline);
            if (current == null)
            {
                var created = CreatePipelineFor(invocation.Proxy.GetType());
                current = Interlocked.CompareExchange(ref pipeline, created, null) ?? created;
            }

            if (invocation.Method.DeclaringType == typeof(IStunt))
            {
                invocation.ReturnValue = current.Behaviors;
                return;
            }

            var parameters = parameterCache.GetValue(invocation.Method, static m => m.GetParameters());
            Argument[] args;
            if (parameters.Length == 0)
            {
                args = Array.Empty<Argument>();
            }
            else
            {
                args = new Argument[parameters.Length];
                for (var i = 0; i < parameters.Length; i++)
                    args[i] = new ObjectArgument(parameters[i], invocation.GetArgumentValue(i));
            }

            // An interface member without a default implementation and an abstract member are abstract.
            var hasImplementation = !notImplemented && !invocation.Method.IsAbstract;
            // Proceed continues from the interceptor that runs it, and restarts at this interceptor once
            // the call returned. The captured position lets Invoke run the body after the call too.
            var proceed = hasImplementation ? invocation.CaptureProceedInfo() : null;
            // Castle exposes the declaring method directly except for a delegate mixin.
            var method = invocation.Method;
            if (forwardedMethod != null && method.Name == forwardedMethod.Name)
                MethodInvocation.WithContract(method, forwardedMethod.DeclaringType!);

            var input = new MethodInvocation(invocation.Proxy, method,
                (target, m) =>
                {
                    if (!ReferenceEquals(target, invocation.Proxy))
                        return Forward(target, forwardedMethod ?? invocation.GetConcreteMethod(), m);
                    if (proceed == null)
                        throw new NotImplementedException();

                    // We need to adapt the invocation so it uses the potentially
                    // updated values from the pipeline.
                    var argCount = m.Arguments.Count;
                    for (var i = 0; i < argCount; i++)
                        invocation.SetArgumentValue(i, m.Arguments.GetValue(i));

                    // Castle calls the base member directly (no reflection), so what the member
                    // throws propagates unchanged, as from the invoker of a compiled stunt.
                    proceed.Invoke();

                    // return the new values, including arguments.
                    if (argCount == 0)
                        return m.CreateValueReturn(invocation.ReturnValue, m.Arguments);

                    var updated = new Argument[argCount];
                    for (var i = 0; i < argCount; i++)
                        updated[i] = m.Arguments[i].WithRawValue(invocation.GetArgumentValue(i));

                    return m.CreateValueReturn(invocation.ReturnValue, new ArgumentCollection(updated));
                },
                args.Length == 0 ? new ArgumentCollection() : new ArgumentCollection(args),
                hasImplementation);

            var returns = current.Invoke(input);
            var exception = returns.Exception;

            if (exception != null)
                ExceptionDispatchInfo.Capture(exception).Throw();

            invocation.ReturnValue = returns.ReturnValue;
            if (returns.Outputs.Count > 0)
            {
                // Only writable ref/out slots are written back, never in or by-value parameters.
                var methodParameters = invocation.Method.GetParameters();
                foreach (var output in returns.Outputs)
                {
                    var position = output.Parameter.Position;
                    var p = methodParameters[position];
                    if (p.ParameterType.IsByRef && (!p.IsIn || p.IsOut))
                        invocation.SetArgumentValue(position, output.RawValue);
                }
            }
        }

        // Runs the member on another instance, as the invoker of a compiled stunt does.
        // The exception of that instance propagates unchanged.
        static IMethodReturn Forward(object target, MethodInfo method, IMethodInvocation invocation)
        {
            var count = invocation.Arguments.Count;
            var values = new object?[count];
            for (var i = 0; i < count; i++)
                values[i] = invocation.Arguments.GetValue(i);

            object? result;
            try
            {
                result = method.Invoke(target, values);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }

            if (count == 0)
                return invocation.CreateValueReturn(result, invocation.Arguments);

            var updated = new Argument[count];
            for (var i = 0; i < count; i++)
                updated[i] = invocation.Arguments[i].WithRawValue(values[i]);

            return invocation.CreateValueReturn(result, new ArgumentCollection(updated));
        }

        static BehaviorPipeline CreatePipelineFor(Type proxyType)
            => createPipelineFactories.GetOrAdd(proxyType, type =>
            {
                var expression = (Expression<Func<BehaviorPipeline>>)expressionFactory
                    .MakeGenericMethod(type)
                    .Invoke(null, null);

                return expression.Compile();
            }).Invoke();

        static Expression<Func<BehaviorPipeline>> CreatePipeline<TStunt>() => () => BehaviorPipelineFactory.Default.CreatePipeline<TStunt>();
    }
}
