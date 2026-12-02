using System;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Stunts
{
    /// <summary>
    /// Logs a call, records its duration in seconds, and writes an activity named for the member.
    /// </summary>
    /// <remarks>
    /// Add this behavior first. The pipeline runs the first behavior outermost, so one activity and one
    /// duration cover every behavior added after it. The duration is <see cref="ProceedOutcome.Elapsed"/>
    /// and includes the time until a returned <see cref="Task"/> or <see cref="ValueTask"/> completes.
    /// <para>
    /// The histogram records seconds, tagged with <c>stunts.type</c> (the full name of the stunt type),
    /// <c>stunts.member</c> (the member name) and, when the call fails or is canceled, <c>error.type</c>
    /// (the full name of the exception type).
    /// </para>
    /// <para>
    /// The activity is tagged with <c>stunts.type</c>, <c>stunts.member</c>, <c>stunts.argument.&lt;name&gt;</c>
    /// for each argument the redaction does not drop and, when the call fails, <c>error.type</c>. Its status is
    /// <see cref="ActivityStatusCode.Ok"/> or <see cref="ActivityStatusCode.Error"/>, and stays unset when the call is canceled.
    /// </para>
    /// <para>
    /// The log event (<see cref="StuntInvocation"/>) states the outcome (<c>ok</c>, <c>error</c> or <c>canceled</c>),
    /// the duration in milliseconds and the arguments.
    /// </para>
    /// </remarks>
    /// <param name="logger">Receives one event per settled call.</param>
    /// <param name="duration">Duration histogram, in seconds. Create it with unit <c>s</c>.</param>
    /// <param name="activities">Activity source. <see cref="Source"/> is used when this is <see langword="null"/>.</param>
    /// <param name="redact">Optional projection of arguments before they are logged or tagged.</param>
    /// <exception cref="ArgumentNullException"><paramref name="logger"/> or <paramref name="duration"/> is <see langword="null"/>.</exception>
    public sealed class ObservabilityBehavior(ILogger logger, Histogram<double> duration, ActivitySource? activities = null, ObservabilityRedaction? redact = null) : IStuntBehavior
    {
        /// <summary>Event name <c>StuntInvocation</c>.</summary>
        public static EventId StuntInvocation { get; } = new(1, "StuntInvocation");

        /// <summary>Activity source named <c>Stunts</c>.</summary>
        public static ActivitySource Source { get; } = new("Stunts");

        readonly ILogger log = logger ?? throw new ArgumentNullException(nameof(logger));
        readonly Histogram<double> histogram = duration ?? throw new ArgumentNullException(nameof(duration));
        readonly ActivitySource source = activities ?? Source;

        /// <summary>
        /// Observes every call with <paramref name="logger"/> and a histogram named
        /// <c>stunts.invocation.duration</c> (unit <c>s</c>) on <paramref name="meter"/>.
        /// Activities come from <see cref="Source"/>.
        /// </summary>
        /// <param name="logger">Receives one event per settled call.</param>
        /// <param name="meter">Owns the duration histogram.</param>
        /// <param name="redact">Optional projection of arguments before they are logged or tagged.</param>
        /// <exception cref="ArgumentNullException"><paramref name="logger"/> or <paramref name="meter"/> is <see langword="null"/>.</exception>
        public ObservabilityBehavior(ILogger logger, Meter meter, ObservabilityRedaction? redact = null)
            : this(logger, CreateDuration(meter), Source, redact)
        {
        }

        /// <summary>
        /// Returns a behavior that uses this instance's logger, histogram, and activity source with <paramref name="redact"/>.
        /// </summary>
        /// <param name="redact">Projection of arguments before they are logged or tagged.</param>
        /// <exception cref="ArgumentNullException"><paramref name="redact"/> is <see langword="null"/>.</exception>
        public ObservabilityBehavior WithRedaction(ObservabilityRedaction redact)
        {
            if (redact == null)
                throw new ArgumentNullException(nameof(redact));

            return new ObservabilityBehavior(log, histogram, source, redact);
        }

        /// <summary>Observes every invocation.</summary>
        public bool AppliesTo(IMethodInvocation invocation) => true;

        /// <summary>
        /// Redacts arguments, starts an activity named for the member, and calls <paramref name="next"/> once through <c>Proceed</c>.
        /// A synchronous exception is recorded and then propagates. An awaitable is returned immediately and observed when it settles.
        /// </summary>
        public IMethodReturn Execute(IMethodInvocation invocation, ExecuteHandler next)
        {
            var projection = new ObservabilityArguments(invocation);
            redact?.Invoke(invocation, projection);

            var member = invocation.MethodBase.Name;
            var stuntType = StuntType(invocation.Target);
            var previous = Activity.Current;
            var activity = source.StartActivity(member, ActivityKind.Internal);
            if (activity != null)
            {
                try
                {
                    activity.SetTag("stunts.type", stuntType);
                    activity.SetTag("stunts.member", member);
                    projection.Tag(activity);
                }
                catch
                {
                    try { activity.Dispose(); } catch { }
                    if (Activity.Current == activity)
                        Activity.Current = previous;
                    throw;
                }
            }

            try
            {
                var result = invocation.Proceed(next, (outcome, again) =>
                {
                    Observe(outcome, activity, stuntType, member, projection);
                    return new ValueTask<ProceedOutcome>(outcome);
                });

                // For async members, the async state machine has already captured the activity in its
                // ExecutionContext; restore the caller's Activity.Current so subsequent calls don't inherit it.
                if (activity != null && Activity.Current == activity && AsyncRegistry.GetAwaitableType(invocation.MethodBase) != null)
                    Activity.Current = previous;

                return result;
            }
            catch
            {
                try { activity?.Dispose(); } catch { }
                if (activity != null && Activity.Current == activity)
                    Activity.Current = previous;
                throw;
            }
        }

        void Observe(ProceedOutcome outcome, Activity? activity, string stuntType, string member, ObservabilityArguments projection)
        {
            var errorType = outcome.Exception?.GetType().FullName;
            try
            {
                if (activity != null && outcome.Exception is not OperationCanceledException)
                {
                    activity.SetStatus(outcome.Exception == null ? ActivityStatusCode.Ok : ActivityStatusCode.Error);
                    if (errorType != null)
                        activity.SetTag("error.type", errorType);
                }
            }
            catch
            {
                // A listener failure must not replace the invocation outcome.
            }

            try
            {
                var tags = new TagList
                {
                    { "stunts.type", stuntType },
                    { "stunts.member", member },
                };
                if (errorType != null)
                    tags.Add("error.type", errorType);

                histogram.Record(outcome.Elapsed.TotalSeconds, tags);
            }
            catch
            {
                // A listener failure must not replace the invocation outcome.
            }

            try
            {
                var level = outcome.Exception switch
                {
                    null => LogLevel.Information,
                    OperationCanceledException => LogLevel.Warning,
                    _ => LogLevel.Error
                };
                if (log.IsEnabled(level))
                {
                    log.Log(
                        level,
                        StuntInvocation,
                        outcome.Exception is OperationCanceledException ? null : outcome.Exception,
                        "{StuntType}.{Member} {Status} in {DurationMilliseconds} ms {Arguments}",
                        stuntType,
                        member,
                        Status(outcome),
                        outcome.Elapsed.TotalMilliseconds,
                        projection.Format());
                }
            }
            catch
            {
                // A logger failure must not replace the invocation outcome.
            }

            try
            {
                activity?.Dispose();
            }
            catch
            {
                // Stopping the activity must not replace the invocation outcome.
            }
        }

        static Histogram<double> CreateDuration(Meter meter)
        {
            if (meter == null)
                throw new ArgumentNullException(nameof(meter));

            return meter.CreateHistogram<double>("stunts.invocation.duration", unit: "s");
        }

        static string StuntType(object target)
        {
            var type = target.GetType();
            return type.FullName ?? type.Name;
        }

        static string Status(ProceedOutcome outcome)
            => outcome.Exception switch
            {
                null => "ok",
                OperationCanceledException => "canceled",
                _ => "error"
            };
    }

    /// <summary>
    /// Projects invocation arguments before <see cref="ObservabilityBehavior"/> logs or tags them.
    /// </summary>
    /// <param name="invocation">The invocation whose arguments can be dropped or replaced.</param>
    /// <param name="arguments">The display projection. The target receives the original arguments.</param>
    public delegate void ObservabilityRedaction(IMethodInvocation invocation, ObservabilityArguments arguments);
}
