using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Stunts
{
    /// <summary>
    /// Simple behavior that keeps track of all invocations.
    /// </summary>
    [DebuggerDisplay("Count = {Invocations.Count}")]
    public sealed class RecordingBehavior : IStuntBehavior
    {
        readonly RecordedInvocationCollection invocations = new();

        /// <summary>
        /// A thread-safe view of all invocations and their results.
        /// </summary>
        public IReadOnlyList<RecordedInvocation> Invocations => invocations;

        /// <summary>
        /// Invocation recording applies to all invocations, so it 
        /// always returns <see langword="true"/>.
        /// </summary>
        public bool AppliesTo(IMethodInvocation invocation) => true;

        /// <summary>
        /// Invokes the next behavior in the pipeline and records 
        /// the invocation and the result.
        /// </summary>
        public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
        {
            IMethodReturn result;
            try
            {
                result = next(invocation);
            }
            catch (Exception ex)
            {
                invocations.Add(new RecordedInvocation(invocation, invocation.CreateExceptionReturn(ex)));
                throw;
            }

            invocations.Add(new RecordedInvocation(invocation, result));
            return result;
        }

        /// <summary>
        /// Returns the friendly rendering of all invocations performed.
        /// </summary>
        public override string ToString() => string.Join(Environment.NewLine, Invocations.Select(i => i.Return.ToString()));

        sealed class RecordedInvocationCollection : IReadOnlyList<RecordedInvocation>
        {
            readonly object gate = new();
            readonly List<RecordedInvocation> items = new();

            public void Add(RecordedInvocation item)
            {
                lock (gate)
                    items.Add(item);
            }

            public int Count
            {
                get
                {
                    lock (gate)
                        return items.Count;
                }
            }

            public RecordedInvocation this[int index]
            {
                get
                {
                    lock (gate)
                        return items[index];
                }
            }

            public IEnumerator<RecordedInvocation> GetEnumerator()
            {
                RecordedInvocation[] snapshot;
                lock (gate)
                    snapshot = items.ToArray();

                return ((IEnumerable<RecordedInvocation>)snapshot).GetEnumerator();
            }

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        /// <summary>
        /// A recorded invocation.
        /// </summary>
        public sealed class RecordedInvocation
        {
            /// <summary>
            /// Creates a recorded invocation entry.
            /// </summary>
            public RecordedInvocation(IMethodInvocation invocation, IMethodReturn @return)
                => (Invocation, Return)
                = (invocation, @return);

            /// <summary>
            /// The recorded invocation.
            /// </summary>
            public IMethodInvocation Invocation { get; }

            /// <summary>
            /// The recorded return from the invocation.
            /// </summary>
            public IMethodReturn Return { get; }

            /// <summary>
            /// Provides a friendly rendering of the recorded invocation.
            /// </summary>
            public override string ToString() => Return.ToString() ?? string.Empty;
        }
    }
}
