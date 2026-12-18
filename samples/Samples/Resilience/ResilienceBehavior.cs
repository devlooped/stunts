using System;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Polly;
using Stunts;

namespace Samples.Resilience
{
    /// <summary>
    /// Runs every call of a stunt through a Polly <see cref="ResiliencePipeline"/>: retries,
    /// timeouts, circuit breakers and rate limiters apply to the rest of the pipeline.
    /// </summary>
    /// <remarks>
    /// Polly gives each attempt a cancellation token linked to the caller's, which replaces the
    /// <see cref="CancellationToken"/> argument of that attempt, so a timeout cancels the call it
    /// times out. Polly decides on exceptions, so a failed attempt throws for Polly to see it, and
    /// what escapes the pipeline fails the call (an <see cref="OperationCanceledException"/> cancels
    /// a task).
    /// </remarks>
    public sealed class ResilienceBehavior(ResiliencePipeline pipeline) : IStuntBehavior
    {
        public bool AppliesTo(IMethodInvocation invocation) => !invocation.MethodBase.IsConstructor;

        public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
        {
            var caller = invocation.Arguments.Select(x => x.RawValue).OfType<CancellationToken>().FirstOrDefault();

            return invocation.ProceedAround(next, attempt => IsAwaitable(invocation.MethodBase)
                ? pipeline.ExecuteAsync(static (attempt, token) => AttemptAsync(attempt, token), attempt, caller)
                // The attempts of a synchronous member complete synchronously, and so must the pipeline.
                : new(pipeline.Execute(static (attempt, token) => AttemptAsync(attempt, token).GetAwaiter().GetResult(), attempt, caller)));
        }

        static async ValueTask<ProceedOutcome> AttemptAsync(ProceedAttempt attempt, CancellationToken token)
        {
            var outcome = await attempt(token);
            if (outcome.Exception is { } exception)
                ExceptionDispatchInfo.Throw(exception);

            return outcome;
        }

        static bool IsAwaitable(MethodBase method)
            => method is MethodInfo { ReturnType: var type } &&
               (typeof(Task).IsAssignableFrom(type) || type == typeof(ValueTask) ||
                (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ValueTask<>)));
    }
}
