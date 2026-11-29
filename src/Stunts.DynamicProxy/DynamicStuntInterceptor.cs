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

        readonly bool notImplemented;
        BehaviorPipeline? pipeline;

        internal DynamicStuntInterceptor(bool notImplemented) => this.notImplemented = notImplemented;

        public IList<IStuntBehavior> Behaviors => Volatile.Read(ref pipeline)!.Behaviors;

        public virtual void Intercept(IInvocation invocation)
        {
            var current = Volatile.Read(ref pipeline);
            if (current == null)
            {
                var created = createPipelineFactories.GetOrAdd(invocation.Proxy.GetType(), type =>
                {
                    var expression = (Expression<Func<BehaviorPipeline>>)expressionFactory
                        .MakeGenericMethod(type)
                        .Invoke(null, null);

                    return expression.Compile();
                }).Invoke();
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

            var input = new MethodInvocation(invocation.Proxy, invocation.Method,
                (target, m) =>
                {
                    try
                    {
                        if (notImplemented)
                            throw new NotImplementedException();

                        // We need to adapt the invocation so it uses the potentially 
                        // updated values from the pipeline.
                        var argCount = m.Arguments.Count;
                        for (var i = 0; i < argCount; i++)
                            invocation.SetArgumentValue(i, m.Arguments.GetValue(i));

                        invocation.Proceed();

                        // return the new values, including arguments.
                        if (argCount == 0)
                            return m.CreateValueReturn(invocation.ReturnValue, m.Arguments);

                        var updated = new Argument[argCount];
                        for (var i = 0; i < argCount; i++)
                            updated[i] = m.Arguments[i].WithRawValue(invocation.GetArgumentValue(i));

                        return m.CreateValueReturn(invocation.ReturnValue, new ArgumentCollection(updated));
                    }
                    catch (Exception ex)
                    {
                        return m.CreateExceptionReturn(ex);
                    }
                },
                args.Length == 0 ? new ArgumentCollection() : new ArgumentCollection(args));

            var returns = current.Invoke(input);
            var exception = returns.Exception;

            if (exception != null)
                ExceptionDispatchInfo.Capture(exception).Throw();

            invocation.ReturnValue = returns.ReturnValue;
            if (returns.Outputs.Count > 0)
            {
                foreach (var output in returns.Outputs)
                    invocation.SetArgumentValue(output.Parameter.Position, output.RawValue);
            }
        }

        static Expression<Func<BehaviorPipeline>> CreatePipeline<TStunt>() => () => BehaviorPipelineFactory.Default.CreatePipeline<TStunt>();
    }
}
