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
    /// The activity is tagged with <c>stunts.type</c>, <c>stunts.member</c> and, when the call fails, <c>error.type</c>.
    /// Its status is <see cref="ActivityStatusCode.Ok"/> or <see cref="ActivityStatusCode.Error"/>, and stays unset
    /// when the call is canceled.
    /// </para>
    /// <para>
    /// The log event (<see cref="StuntInvocation"/>) states the outcome (<c>ok</c>, <c>error</c> or <c>canceled</c>)
    /// and the duration in milliseconds. A failed call logs its exception as thrown.
    /// </para>
    /// <para>
    /// Argument values, constructor arguments included, are not captured unless <paramref name="redact"/> is given,
    /// or the behavior comes from <see cref="WithArguments"/> or <see cref="WithRedaction"/>. Captured arguments are
    /// logged and tagged as <c>stunts.argument.&lt;name&gt;</c>, except those the redaction drops.
    /// </para>
    /// </remarks>
    /// <param name="logger">Receives one event per settled call.</param>
    /// <param name="duration">Duration histogram, in seconds. Create it with unit <c>s</c>.</param>
    /// <param name="activities">Activity source. <see cref="Source"/> is used when this is <see langword="null"/>.</param>
    /// <param name="redact">
    /// Optional projection of arguments before they are logged or tagged. When <see langword="null"/>, arguments are not captured.
    /// </param>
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
        readonly ObservabilityRedaction? redaction = redact;
        readonly bool capture = redact != null;

        ObservabilityBehavior(ILogger logger, Histogram<double> duration, ActivitySource activities, ObservabilityRedaction? redact, bool capture)
            : this(logger, duration, activities, redact)
            => this.capture = capture;

        /// <summary>
        /// Observes every call with <paramref name="logger"/> and a histogram named
        /// <c>stunts.invocation.duration</c> (unit <c>s</c>) on <paramref name="meter"/>.
        /// Activities come from <see cref="Source"/>.
        /// </summary>
        /// <param name="logger">Receives one event per settled call.</param>
        /// <param name="meter">Owns the duration histogram.</param>
        /// <param name="redact">
        /// Optional projection of arguments before they are logged or tagged. When <see langword="null"/>, arguments are not captured.
        /// </param>
        /// <exception cref="ArgumentNullException"><paramref name="logger"/> or <paramref name="meter"/> is <see langword="null"/>.</exception>
        public ObservabilityBehavior(ILogger logger, Meter meter, ObservabilityRedaction? redact = null)
            : this(logger, CreateDuration(meter), Source, redact)
        {
        }

        /// <summary>
        /// Returns a behavior that uses this instance's logger, histogram, and activity source, and logs and tags
        /// every argument without redaction.
        /// </summary>
        public ObservabilityBehavior WithArguments() => new(log, histogram, source, null, capture: true);

        /// <summary>
        /// Returns a behavior that uses this instance's logger, histogram, and activity source, and logs and tags
        /// the arguments as <paramref name="redact"/> projects them.
        /// </summary>
        /// <param name="redact">
        /// Projection of arguments before they are logged or tagged. It runs before the call, constructors included,
        /// and an exception it throws propagates to the caller before the target runs.
        /// </param>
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
        /// Captures and redacts arguments when configured, starts an activity named for the member, and calls
        /// <paramref name="next"/> once through <c>Proceed</c>. A synchronous exception is recorded and then propagates.
        /// An awaitable is returned immediately and observed when it settles. Each async stream enumeration
        /// is observed from acquiring the enumerator until it completes or is disposed.
        /// </summary>
        public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
        {
            ObservabilityArguments? projection = null;
            if (capture)
            {
                // Redaction fails closed: it runs before the activity starts and before the target.
                projection = new ObservabilityArguments(invocation);
                redaction?.Invoke(invocation, projection);
            }

            var member = invocation.MethodBase.Name;
            var stuntType = StuntType(invocation.Target);
            if (AsyncRegistry.GetStreamElementType(invocation.MethodBase) != null)
            {
                var started = Stopwatch.GetTimestamp();
                var result = invocation.ProceedStream(next, () =>
                {
                    var ambient = Activity.Current;
                    try
                    {
                        return new StreamObservation(this, StartActivity(stuntType, member, projection, ambient), stuntType, member, projection);
                    }
                    finally
                    {
                        Activity.Current = ambient;
                    }
                });

                if (result.Exception is Exception failure)
                {
                    var failedCall = StartActivity(stuntType, member, projection, Activity.Current);
                    Observe(failure, false, Stopwatch.GetElapsedTime(started), failedCall, stuntType, member, projection);
                }
                return result;
            }

            var previous = Activity.Current;
            var activity = StartActivity(stuntType, member, projection, previous);

            try
            {
                var result = invocation.Proceed(next, (outcome, again) =>
                {
                    Observe(outcome.Exception, outcome.IsCanceled, outcome.Elapsed, activity, stuntType, member, projection);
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

        Activity? StartActivity(string stuntType, string member, ObservabilityArguments? projection, Activity? previous)
        {
            Activity? activity = null;
            try
            {
                activity = source.StartActivity(member, ActivityKind.Internal);
                if (activity != null)
                {
                    activity.SetTag("stunts.type", stuntType);
                    activity.SetTag("stunts.member", member);
                    projection?.Tag(activity);
                }

                return activity;
            }
            catch
            {
                // A listener failure must not prevent the call. StartActivity makes the new activity current
                // before notifying listeners, so restore the caller's activity even when none was returned.
                try { activity?.Dispose(); } catch { }
                Activity.Current = previous;
                return null;
            }
        }

        void Observe(Exception? exception, bool canceled, TimeSpan elapsed, Activity? activity,
            string stuntType, string member, ObservabilityArguments? projection)
        {
            var failure = canceled ? null : exception;
            var errorType = canceled
                ? exception?.GetType().FullName ?? typeof(OperationCanceledException).FullName
                : failure?.GetType().FullName;
            try
            {
                if (activity != null && !canceled)
                {
                    activity.SetStatus(failure == null ? ActivityStatusCode.Ok : ActivityStatusCode.Error);
                    if (failure != null)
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

                histogram.Record(elapsed.TotalSeconds, tags);
            }
            catch
            {
                // A listener failure must not replace the invocation outcome.
            }

            try
            {
                var level = canceled ? LogLevel.Warning : failure == null ? LogLevel.Information : LogLevel.Error;
                if (log.IsEnabled(level))
                {
                    log.Log(
                        level,
                        StuntInvocation,
                        failure,
                        "{StuntType}.{Member} {Status} in {DurationMilliseconds} ms {Arguments}",
                        stuntType,
                        member,
                        canceled ? "canceled" : failure == null ? "ok" : "error",
                        elapsed.TotalMilliseconds,
                        projection?.Format() ?? string.Empty);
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

        sealed class StreamObservation(ObservabilityBehavior owner, Activity? activity, string stuntType, string member,
            ObservabilityArguments? projection) : AsyncStreamInterceptor
        {
            public override ValueTask<bool> OnMoveNextAsync(IMethodInvocation invocation, Func<ValueTask<bool>> moveNext)
                => InActivity(moveNext);

            public override ValueTask OnDisposeAsync(IMethodInvocation invocation, Func<ValueTask> dispose)
                => InActivity(dispose);

            public override ValueTask<StreamOutcome> OnCompletedAsync(IMethodInvocation invocation, StreamOutcome outcome)
            {
                owner.Observe(outcome.Exception, outcome.IsCanceled, outcome.Elapsed, activity, stuntType, member, projection);
                return new(outcome);
            }

            T InActivity<T>(Func<T> step)
            {
                if (activity == null)
                    return step();

                var ambient = Activity.Current;
                Activity.Current = activity;
                try
                {
                    return step();
                }
                finally
                {
                    Activity.Current = ambient;
                }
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
    }

    /// <summary>
    /// Projects invocation arguments before <see cref="ObservabilityBehavior"/> logs or tags them.
    /// </summary>
    /// <param name="invocation">The invocation whose arguments can be dropped or replaced.</param>
    /// <param name="arguments">The display projection. The target receives the original arguments.</param>
    public delegate void ObservabilityRedaction(IMethodInvocation invocation, ObservabilityArguments arguments);
}
