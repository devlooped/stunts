#pragma warning disable IDE0079
#pragma warning disable CS0436
using System;
using System.Collections.Generic;
using Xunit;

namespace Stunts.Scenarios.InvocationErgonomics
{
    /// <summary>
    /// WithReturnValue and WithArguments on compiled stunts: outputs, context, skipped behaviors and the member body survive.
    /// </summary>
    public class Test : IRunnable
    {
        public void Run()
        {
            WithReturnValue_KeepsOutputsAndContext();
            WithReturnValue_KeepsRefOutputs();
            WithReturnValue_RejectsAFailedReturn();
            WithArguments_RunsTheMemberBodyWithTheCopiedArguments();
            WithArguments_KeepsOutputsOfTheMember();
            WithArguments_SharesContextAndSkipBehaviors();
            WithArguments_RejectsUnknownArgument();
        }

        public void WithReturnValue_KeepsOutputsAndContext()
        {
            Pager pager = Stunt.For<Pager>()
                .AddBehavior((call, next) =>
                {
                    call.Context["seen"] = "outer";
                    var result = next(call);
                    var replaced = result.WithReturnValue(false);
                    Assert.Equal("outer", replaced.Context["seen"]);
                    Assert.Equal(10, replaced.Outputs.GetValue("total"));
                    Assert.True((bool)result.ReturnValue!);
                    return replaced;
                }, call => call.MethodBase.Name == nameof(Pager.TryPage))
                .ToObject();

            Assert.False(pager.TryPage(5, out var total));
            Assert.Equal(10, total);
        }

        public void WithReturnValue_KeepsRefOutputs()
        {
            Pager pager = Stunt.For<Pager>()
                .AddBehavior((call, next) => next(call).WithReturnValue("replaced"),
                    call => call.MethodBase.Name == nameof(Pager.Bump))
                .ToObject();

            var cursor = 1;
            Assert.Equal("replaced", pager.Bump(ref cursor));
            Assert.Equal(2, cursor);
        }

        public void WithReturnValue_RejectsAFailedReturn()
        {
            InvalidOperationException? rejected = null;
            Pager pager = Stunt.For<Pager>()
                .AddBehavior((call, next) =>
                {
                    var result = next(call);
                    Assert.NotNull(result.Exception);
                    rejected = Assert.Throws<InvalidOperationException>(() => result.WithReturnValue("x"));
                    return result;
                }, call => call.MethodBase.Name == nameof(Pager.Fail))
                .ToObject();

            Assert.Throws<ArgumentException>(() => pager.Fail());
            Assert.NotNull(rejected);
        }

        public void WithArguments_RunsTheMemberBodyWithTheCopiedArguments()
        {
            IArgumentCollection? original = null;
            Pager pager = Stunt.For<Pager>()
                .AddBehavior((call, next) =>
                {
                    original = call.Arguments;
                    var changed = call.WithArguments(args => args.Set("pageSize", 50));
                    Assert.NotSame(call.Arguments, changed.Arguments);
                    Assert.Equal(5, call.Arguments.Get<int>("pageSize"));
                    Assert.Equal(50, changed.Arguments.Get<int>("pageSize"));
                    Assert.Same(call.Target, changed.Target);
                    Assert.Equal(call.HasImplementation, changed.HasImplementation);
                    return next(changed);
                }, call => call.MethodBase.Name == nameof(Pager.Describe))
                .ToObject();

            Assert.Equal("size=50", pager.Describe(5));
            Assert.Equal(5, original!.Get<int>("pageSize"));
        }

        public void WithArguments_KeepsOutputsOfTheMember()
        {
            Pager pager = Stunt.For<Pager>()
                .AddBehavior((call, next) => next(call.WithArguments(args => args.Set("pageSize", 7))),
                    call => call.MethodBase.Name == nameof(Pager.TryPage))
                .ToObject();

            Assert.True(pager.TryPage(5, out var total));
            Assert.Equal(14, total);
        }

        public void WithArguments_SharesContextAndSkipBehaviors()
        {
            var skipped = 0;
            Pager pager = Stunt.For<Pager>()
                .AddBehavior((call, next) =>
                {
                    call.Context["key"] = "value";
                    call.SkipBehavior<Counting>();
                    var changed = call.WithArguments(args => args.Set("pageSize", 9));
                    Assert.Same(call.Context, changed.Context);
                    Assert.Same(call.SkipBehaviors, changed.SkipBehaviors);
                    Assert.Contains(typeof(Counting), changed.SkipBehaviors);
                    return next(changed);
                }, call => call.MethodBase.Name == nameof(Pager.Describe))
                .AddBehavior(new Counting(() => skipped++))
                .ToObject();

            Assert.Equal("size=9", pager.Describe(1));
            Assert.Equal(0, skipped);
        }

        public void WithArguments_RejectsUnknownArgument()
        {
            Pager pager = Stunt.For<Pager>()
                .AddBehavior((call, next) => next(call.WithArguments(args => args.Set("nope", 1))),
                    call => call.MethodBase.Name == nameof(Pager.Describe))
                .ToObject();

            Assert.Throws<KeyNotFoundException>(() => pager.Describe(1));
        }

        public class Counting : IStuntBehavior
        {
            readonly Action onExecute;

            public Counting(Action onExecute) => this.onExecute = onExecute;

            public bool AppliesTo(IMethodInvocation invocation) => !invocation.MethodBase.IsConstructor;

            public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
            {
                onExecute();
                return next(invocation);
            }
        }

        public class Pager
        {
            public virtual string Describe(int pageSize) => $"size={pageSize}";

            public virtual bool TryPage(int pageSize, out int total)
            {
                total = pageSize * 2;
                return true;
            }

            public virtual string Bump(ref int cursor)
            {
                cursor++;
                return "bumped";
            }

            public virtual void Fail() => throw new ArgumentException("fail");
        }
    }
}
