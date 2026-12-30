using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Moq;
using Xunit;

namespace Stunts.UnitTests
{
    /// <summary>
    /// <c>ProceedAround</c> lets a behavior work (and await) before, between and after attempts.
    /// The stunt tests run on compiled stunts from the real generator and on dynamic stunts.
    /// </summary>
    public class ProceedAroundTests
    {
        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

        const string Source =
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using Stunts;
            using Xunit;

            public class Service
            {
                public int Calls;
                public List<int> Inputs = new List<int>();
                public List<CancellationToken> Tokens = new List<CancellationToken>();
                // Decides what the n-th call (from 1) does: null succeeds.
                public Func<int, Exception> Fail = n => null;
                public TaskCompletionSource<int> Gate;

                public virtual int Add(int x, int y)
                {
                    var n = ++Calls;
                    Inputs.Add(x);
                    if (Fail(n) is Exception error)
                        throw error;
                    return x + y;
                }

                public virtual Task<int> GetAsync(int x, CancellationToken cancellation) => CoreAsync(x, cancellation);

                // Not virtual: a call from another member does not enter the pipeline again.
                async Task<int> CoreAsync(int x, CancellationToken cancellation)
                {
                    var n = Interlocked.Increment(ref Calls);
                    lock (Inputs)
                    {
                        Inputs.Add(x);
                        Tokens.Add(cancellation);
                    }
                    if (Gate != null)
                        await Gate.Task;
                    await Task.Yield();
                    cancellation.ThrowIfCancellationRequested();
                    if (Fail(n) is Exception error)
                        throw error;
                    return x * 10 + n;
                }

                public virtual ValueTask<int> GetValueAsync(int x, CancellationToken cancellation)
                    => new ValueTask<int>(CoreAsync(x, cancellation));

                public virtual async Task RunAsync(CancellationToken cancellation)
                {
                    Interlocked.Increment(ref Calls);
                    await Task.Yield();
                    cancellation.ThrowIfCancellationRequested();
                }

                public virtual Task<int> ThrowAsync() => throw new ArgumentException("sync");

                public virtual Task<int> CanceledAsync() => Task.FromCanceled<int>(new CancellationToken(true));

                public virtual Task<int> FaultedCancelAsync() => Task.FromException<int>(new OperationCanceledException("faulted"));

                public virtual Task<int> ComputeAsync(int x, out int doubled)
                {
                    var n = ++Calls;
                    doubled = x * 2 + n;
                    return Task.FromResult(x + n);
                }

                public virtual Task<int> TwoTokensAsync(CancellationToken first, CancellationToken second)
                {
                    Calls++;
                    return Task.FromResult(1);
                }
            }

            public class Spans
            {
                public virtual Task<int> LengthAsync(ReadOnlySpan<char> text) => Task.FromResult(text.Length);
            }

            public static class Runner
            {
                static IDisposable Use(bool dynamic) => dynamic ? StuntFactory.UseAmbient(new DynamicStuntFactory()) : null;

                static Service Create(bool dynamic, Func<IMethodInvocation, ProceedAttempt, ValueTask<ProceedOutcome>> around)
                {
                    using var factory = Use(dynamic);
                    var stunt = Stunt.For<Service>();
                    Service service = stunt.ToObject();
                    stunt.AddBehavior((call, next) => call.ProceedAround(next, attempt => around(call, attempt)));
                    return service;
                }

                static async Task<T> Within<T>(Task<T> task) => await task.WaitAsync(TimeSpan.FromSeconds(30));

                public static async Task AwaitsBeforeTheFirstAttempt(bool dynamic)
                {
                    var before = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var service = Create(dynamic, async (call, attempt) =>
                    {
                        await before.Task;
                        return await attempt();
                    });

                    var task = service.GetAsync(4, CancellationToken.None);

                    Assert.False(task.IsCompleted);
                    Assert.Equal(0, service.Calls);

                    before.SetResult(true);
                    Assert.Equal(41, await Within(task));
                    Assert.Equal(1, service.Calls);
                }

                public static async Task RetriesWithATokenPerAttempt(bool dynamic, bool valueTask)
                {
                    var tokens = new List<CancellationToken>();
                    var service = Create(dynamic, async (call, attempt) =>
                    {
                        ProceedOutcome outcome = default;
                        for (var i = 0; i < 3; i++)
                        {
                            using var timeout = new CancellationTokenSource();
                            tokens.Add(timeout.Token);
                            outcome = await attempt(timeout.Token);
                            // The next attempt gets the arguments the call started with.
                            call.Arguments.SetValue(0, 100);
                            if (outcome.Exception == null)
                                break;
                        }
                        return outcome;
                    });
                    service.Fail = n => n < 3 ? new TimeoutException() : null;

                    var result = valueTask
                        ? await Within(service.GetValueAsync(5, CancellationToken.None).AsTask())
                        : await Within(service.GetAsync(5, CancellationToken.None));

                    Assert.Equal(53, result);
                    Assert.Equal(3, service.Calls);
                    Assert.Equal(new[] { 5, 5, 5 }, service.Inputs);
                    Assert.Equal(tokens, service.Tokens);
                }

                public static async Task ZeroAttempts(bool dynamic)
                {
                    var service = Create(dynamic, (call, attempt) => new ValueTask<ProceedOutcome>(ProceedOutcome.FromValue(42)));

                    Assert.Equal(42, service.Add(1, 2));
                    Assert.Equal(42, await Within(service.GetAsync(1, CancellationToken.None)));
                    Assert.Equal(0, service.Calls);
                }

                public static void SynchronousMemberRetries(bool dynamic)
                {
                    var service = Create(dynamic, async (call, attempt) =>
                    {
                        var outcome = await attempt();
                        return outcome.Exception is TimeoutException ? await attempt() : outcome;
                    });
                    service.Fail = n => n == 1 ? new TimeoutException() : null;

                    Assert.Equal(3, service.Add(1, 2));
                    Assert.Equal(2, service.Calls);
                }

                public static async Task SynchronousMemberCannotWait(bool dynamic)
                {
                    var resumed = new TaskCompletionSource<ProceedOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var service = Create(dynamic, async (call, attempt) =>
                    {
                        await Task.Yield();
                        var outcome = await attempt();
                        resumed.SetResult(outcome);
                        return outcome;
                    });

                    var thrown = Assert.Throws<InvalidOperationException>(() => service.Add(1, 2));
                    Assert.Contains("Add", thrown.Message);

                    // The suspended callback cannot run the member any more.
                    var late = await Within(resumed.Task);
                    Assert.IsType<InvalidOperationException>(late.Exception);
                    Assert.Equal(0, service.Calls);
                }

                public static async Task CancellationIsNotAFault(bool dynamic)
                {
                    var outcomes = new List<ProceedOutcome>();
                    var service = Create(dynamic, async (call, attempt) =>
                    {
                        var outcome = await attempt();
                        outcomes.Add(outcome);
                        return outcome;
                    });

                    var canceled = service.CanceledAsync();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Within(canceled));
                    Assert.True(canceled.IsCanceled);
                    Assert.True(outcomes[0].IsCanceled);

                    var faulted = service.FaultedCancelAsync();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Within(faulted));
                    Assert.True(faulted.IsFaulted);
                    Assert.False(outcomes[1].IsCanceled);
                    Assert.IsType<OperationCanceledException>(outcomes[1].Exception);
                }

                public static async Task CanceledTokenCancelsTheAttempt(bool dynamic)
                {
                    ProceedOutcome seen = default;
                    var service = Create(dynamic, async (call, attempt) => seen = await attempt(new CancellationToken(true)));

                    var task = service.RunAsync(CancellationToken.None);
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(30)));
                    Assert.True(task.IsCanceled);
                    Assert.True(seen.IsCanceled);
                }

                public static async Task AroundExceptionsSettleTheAwaitable(bool dynamic)
                {
                    var service = Create(dynamic, async (call, attempt) =>
                    {
                        await Task.Yield();
                        if (call.Arguments.GetValue(0) is 1)
                            throw new OperationCanceledException();
                        throw new FormatException();
                    });

                    var canceled = service.GetAsync(1, CancellationToken.None);
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Within(canceled));
                    Assert.True(canceled.IsCanceled);

                    var faulted = service.GetAsync(2, CancellationToken.None);
                    await Assert.ThrowsAsync<FormatException>(() => Within(faulted));
                    Assert.True(faulted.IsFaulted);
                }

                public static void SynchronousFailureOfTheOnlyAttemptIsThrown(bool dynamic)
                {
                    var service = Create(dynamic, (call, attempt) => attempt());

                    var thrown = Assert.Throws<ArgumentException>(() => { _ = service.ThrowAsync(); });
                    Assert.Equal("sync", thrown.Message);
                }

                public static async Task OverlappingAttemptsFail(bool dynamic)
                {
                    ProceedOutcome second = default;
                    var service = Create(dynamic, async (call, attempt) =>
                    {
                        var first = attempt();
                        second = await attempt();
                        return await first;
                    });
                    service.Gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

                    var task = service.GetAsync(1, CancellationToken.None);
                    service.Gate.SetResult(0);

                    Assert.Equal(11, await Within(task));
                    Assert.IsType<InvalidOperationException>(second.Exception);
                    Assert.Equal(1, service.Calls);
                }

                public static async Task AttemptClosesWhenAroundCompletes(bool dynamic)
                {
                    ProceedAttempt captured = null;
                    var service = Create(dynamic, (call, attempt) =>
                    {
                        captured = attempt;
                        return attempt();
                    });

                    Assert.Equal(11, await Within(service.GetAsync(1, CancellationToken.None)));

                    var late = await captured();
                    Assert.IsType<InvalidOperationException>(late.Exception);
                    Assert.Equal(1, service.Calls);
                }

                public static async Task AmbiguousTokenFails(bool dynamic)
                {
                    ProceedOutcome substituted = default;
                    var service = Create(dynamic, async (call, attempt) =>
                    {
                        substituted = await attempt(CancellationToken.None);
                        return await attempt();
                    });

                    Assert.Equal(1, await Within(service.TwoTokensAsync(default, default)));
                    var error = Assert.IsType<InvalidOperationException>(substituted.Exception);
                    Assert.Contains("TwoTokensAsync", error.Message);
                    Assert.Equal(1, service.Calls);
                }

                public static async Task<string> OutputsOfTheSelectedAttempt(bool dynamic, int select)
                {
                    var service = Create(dynamic, async (call, attempt) =>
                    {
                        var first = await attempt();
                        var second = await attempt();
                        return select == 1 ? first : second;
                    });

                    var task = service.ComputeAsync(10, out var doubled);
                    return $"{await Within(task)},{doubled}";
                }

                public static async Task<string> NotDeferrableAfterSuspension(bool dynamic, string shape)
                {
                    var service = Create(dynamic, async (call, attempt) =>
                    {
                        if (shape == "before")
                        {
                            await Task.Yield();
                            return await attempt();
                        }

                        var outcome = await attempt();
                        await Task.Yield();
                        return shape == "retry" ? await attempt() : outcome;
                    });

                    var task = service.ComputeAsync(10, out var doubled);
                    try
                    {
                        return $"{await Within(task)},{doubled},{service.Calls}";
                    }
                    catch (InvalidOperationException e)
                    {
                        Assert.Contains("'doubled'", e.Message);
                        return $"failed,{doubled},{service.Calls}";
                    }
                }

                public static async Task<string> HoldersAfterSuspension(string shape)
                {
                    var stunt = Stunt.For<Spans>();
                    Spans spans = stunt.ToObject();
                    stunt.AddBehavior((call, next) => call.ProceedAround(next, async attempt =>
                    {
                        if (shape == "eager")
                            return await attempt();

                        await Task.Yield();
                        return await attempt();
                    }));

                    var task = spans.LengthAsync("hello".AsSpan());
                    try
                    {
                        return (await Within(task)).ToString();
                    }
                    catch (InvalidOperationException e)
                    {
                        Assert.Contains("'text'", e.Message);
                        return "failed";
                    }
                }
            }
            """;

        static readonly Lazy<Assembly> Compiled = new(Compile);

        public static IEnumerable<object[]> Backends() => [[false], [true]];

        [Theory]
        [MemberData(nameof(Backends))]
        public Task AwaitsBeforeTheFirstAttempt(bool dynamic) => RunAsync(nameof(AwaitsBeforeTheFirstAttempt), dynamic);

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public Task RetriesWithATokenPerAttempt(bool dynamic, bool valueTask) => RunAsync(nameof(RetriesWithATokenPerAttempt), dynamic, valueTask);

        [Theory]
        [MemberData(nameof(Backends))]
        public Task ZeroAttempts(bool dynamic) => RunAsync(nameof(ZeroAttempts), dynamic);

        [Theory]
        [MemberData(nameof(Backends))]
        public void SynchronousMemberRetries(bool dynamic) => Run(nameof(SynchronousMemberRetries), dynamic);

        [Theory]
        [MemberData(nameof(Backends))]
        public Task SynchronousMemberCannotWait(bool dynamic) => RunAsync(nameof(SynchronousMemberCannotWait), dynamic);

        [Theory]
        [MemberData(nameof(Backends))]
        public Task CancellationIsNotAFault(bool dynamic) => RunAsync(nameof(CancellationIsNotAFault), dynamic);

        [Theory]
        [MemberData(nameof(Backends))]
        public Task CanceledTokenCancelsTheAttempt(bool dynamic) => RunAsync(nameof(CanceledTokenCancelsTheAttempt), dynamic);

        [Theory]
        [MemberData(nameof(Backends))]
        public Task AroundExceptionsSettleTheAwaitable(bool dynamic) => RunAsync(nameof(AroundExceptionsSettleTheAwaitable), dynamic);

        [Theory]
        [MemberData(nameof(Backends))]
        public void SynchronousFailureOfTheOnlyAttemptIsThrown(bool dynamic) => Run(nameof(SynchronousFailureOfTheOnlyAttemptIsThrown), dynamic);

        [Theory]
        [MemberData(nameof(Backends))]
        public Task OverlappingAttemptsFail(bool dynamic) => RunAsync(nameof(OverlappingAttemptsFail), dynamic);

        [Theory]
        [MemberData(nameof(Backends))]
        public Task AttemptClosesWhenAroundCompletes(bool dynamic) => RunAsync(nameof(AttemptClosesWhenAroundCompletes), dynamic);

        [Theory]
        [MemberData(nameof(Backends))]
        public Task AmbiguousTokenFails(bool dynamic) => RunAsync(nameof(AmbiguousTokenFails), dynamic);

        // ComputeAsync(10, out doubled) returns 10 + n and doubled = 20 + n for the n-th call.
        [Theory]
        [InlineData(false, 1, "11,21")]
        [InlineData(false, 2, "12,22")]
        [InlineData(true, 1, "11,21")]
        [InlineData(true, 2, "12,22")]
        public async Task OutputsOfTheSelectedAttempt(bool dynamic, int select, string expected)
            => Assert.Equal(expected, await RunAsync<string>(nameof(OutputsOfTheSelectedAttempt), dynamic, select));

        // An out parameter reaches the caller when the member returns: an attempt that starts later fails
        // without running the member, while one that started before keeps its outputs.
        [Theory]
        [InlineData(false, "before", "failed,0,0")]
        [InlineData(false, "after", "11,21,1")]
        [InlineData(false, "retry", "failed,21,1")]
        [InlineData(true, "before", "failed,0,0")]
        [InlineData(true, "after", "11,21,1")]
        [InlineData(true, "retry", "failed,21,1")]
        public async Task NotDeferrableAfterSuspension(bool dynamic, string shape, string expected)
            => Assert.Equal(expected, await RunAsync<string>(nameof(NotDeferrableAfterSuspension), dynamic, shape));

        // Dynamic stunts cannot intercept ref struct parameters.
        [Theory]
        [InlineData("eager", "5")]
        [InlineData("suspended", "failed")]
        public async Task HoldersAfterSuspension(string shape, string expected)
            => Assert.Equal(expected, await RunAsync<string>(nameof(HoldersAfterSuspension), shape));

        [Fact]
        public void CanDeferDependsOnTheSignature()
        {
            static bool CanDefer(string name)
                => Mock.Of<IMethodInvocation>(x => x.MethodBase == typeof(ISignatures).GetMethod(name)).CanDefer();

            Assert.True(CanDefer(nameof(ISignatures.ByValue)));
            Assert.True(CanDefer(nameof(ISignatures.In)));
            Assert.False(CanDefer(nameof(ISignatures.Ref)));
            Assert.False(CanDefer(nameof(ISignatures.Out)));
            Assert.False(CanDefer(nameof(ISignatures.Span)));
            Assert.False(CanDefer(nameof(ISignatures.InSpan)));
            Assert.False(CanDefer(nameof(ISignatures.Pointer)));
            Assert.False(CanDefer(nameof(ISignatures.FunctionPointer)));
            Assert.False(CanDefer(nameof(ISignatures.RefReturn)));
        }

        [Fact]
        public async Task TokenWithoutCancellationTokenParameterChangesNothing()
        {
            var invocation = MethodInvocation.Create(new object(), typeof(ISignatures).GetMethod(nameof(ISignatures.ByValue))!, 3);
            var seen = 0;

            var result = invocation.ProceedAround(
                call =>
                {
                    seen = (int)call.Arguments.GetValue(0)!;
                    return call.CreateValueReturn(Task.FromResult(seen));
                },
                attempt => attempt(new CancellationToken(true)));

            Assert.Null(result.Exception);
            Assert.Equal(3, seen);
            Assert.Equal(3, await (Task<int>)result.ReturnValue!);
        }

        [Fact]
        public void ThrowingNextSettlesIntoAFailedAttempt()
        {
            var error = new FormatException();
            var invocation = MethodInvocation.Create(new object(), typeof(ISignatures).GetMethod(nameof(ISignatures.Sync))!);
            ProceedOutcome seen = default;

            var result = invocation.ProceedAround(
                call => throw error,
                async attempt =>
                {
                    seen = await attempt();
                    return ProceedOutcome.FromValue(7);
                });

            Assert.Same(error, seen.Exception);
            Assert.Equal(7, result.ReturnValue);
        }

        [Fact]
        public void SynchronousMemberThatAroundFailsThrows()
        {
            var invocation = MethodInvocation.Create(new object(), typeof(ISignatures).GetMethod(nameof(ISignatures.Sync))!);

            var canceled = invocation.ProceedAround(call => call.CreateValueReturn(1), attempt => new(ProceedOutcome.FromCanceled()));
            var thrown = invocation.ProceedAround(call => call.CreateValueReturn(1), attempt => throw new FormatException());

            Assert.IsAssignableFrom<OperationCanceledException>(canceled.Exception);
            Assert.IsType<FormatException>(thrown.Exception);
        }

        // The awaitable completes on another thread while the adapter polls it, so over the iterations the
        // completion lands between any two reads of its state.
        [Theory]
        [InlineData(42, false)]
        [InlineData(42, true)]
        [InlineData("value", false)]
        [InlineData("value", true)]
        public async Task KeepsTheValueOfAnAwaitableThatCompletesWhileItIsUnwrapped<T>(T expected, bool valueTask)
        {
            var adapter = AsyncRegistry.Require(valueTask ? typeof(ValueTask<T>) : typeof(Task<T>));

            for (var i = 0; i < 5000; i++)
            {
                var source = new TaskCompletionSource<T>();
                IMethodReturn returned = valueTask
                    ? new TypedMethodReturn<ValueTask<T>>(null!, new ValueTask<T>(source.Task))
                    : new TypedMethodReturn<Task<T>>(null!, source.Task);
                UnwrappedOutcome failure = default;
                UnwrapStatus status;
                object? value;

                var completing = Task.Run(() => source.SetResult(expected));
                do
                {
                    status = adapter.TryUnwrapCompleted(returned, out value, ref failure);
                }
                while (status == UnwrapStatus.Pending);
                await completing;

                Assert.Equal(UnwrapStatus.Succeeded, status);
                Assert.Equal(expected, value);
            }

            for (var i = 0; i < 5000; i++)
            {
                var source = new TaskCompletionSource<T>();
                object awaitable = valueTask ? new ValueTask<T>(source.Task) : source.Task;
                ValueTask<UnwrappedOutcome> unwrapping;

                var completing = Task.Run(() => source.SetResult(expected));
                do
                {
                    unwrapping = adapter.Unwrap(awaitable);
                }
                while (!unwrapping.IsCompleted);
                await completing;

                var outcome = await unwrapping;
                Assert.Null(outcome.Error);
                Assert.Equal(expected, outcome.Value);
            }
        }

        [Fact]
        public void NullArgumentsThrow()
        {
            var invocation = MethodInvocation.Create(new object(), typeof(ISignatures).GetMethod(nameof(ISignatures.Sync))!);

            Assert.Throws<ArgumentNullException>(() => ProceedExtensions.ProceedAround(null!, call => call.CreateValueReturn(1), attempt => attempt()));
            Assert.Throws<ArgumentNullException>(() => invocation.ProceedAround(null!, attempt => attempt()));
            Assert.Throws<ArgumentNullException>(() => invocation.ProceedAround(call => call.CreateValueReturn(1), null!));
            Assert.Throws<ArgumentNullException>(() => ProceedExtensions.CanDefer(null!));
        }

        public unsafe interface ISignatures
        {
            Task<int> ByValue(int value);
            Task<int> In(in int value);
            Task<int> Ref(ref int value);
            Task<int> Out(out int value);
            Task<int> Span(Span<int> values);
            Task<int> InSpan(in ReadOnlySpan<int> values);
            Task<int> Pointer(int* value);
            Task<int> FunctionPointer(delegate*<void> callback);
            ref int RefReturn();
            int Sync();
        }

        static void Run(string method, params object[] args) => Invoke(method, args);

        static Task RunAsync(string method, params object[] args) => (Task)Invoke(method, args)!;

        static Task<T> RunAsync<T>(string method, params object[] args) => (Task<T>)Invoke(method, args)!;

        static object? Invoke(string method, object[] args)
        {
            try
            {
                return Compiled.Value.GetType("Runner")!.GetMethod(method)!.Invoke(null, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        static Assembly Compile()
        {
            var args = CSharpCommandLineParser.Default.Parse(
                File.ReadAllLines("csc.txt"), ThisAssembly.Project.MSBuildProjectDirectory, sdkDirectory: null);
            var parseOptions = ((CSharpParseOptions)args.ParseOptions)
                .WithLanguageVersion(LanguageVersion.Latest)
                .WithFeatures(Enumerable.Empty<KeyValuePair<string, string>>());
            var libs = new HashSet<string>(File.ReadAllLines("lib.txt"), StringComparer.OrdinalIgnoreCase)
                .Distinct(FileNameEqualityComparer.Default)
                .ToDictionary(x => Path.GetFileName(x));
            var metadata = args.MetadataReferences
                .Select(x => libs.TryGetValue(Path.GetFileName(x.Reference), out var lib)
                    ? MetadataReference.CreateFromFile(lib)
                    : MetadataReference.CreateFromFile(x.Reference));

            var compilation = CSharpCompilation.Create(
                nameof(ProceedAroundTests),
                new[]
                {
                    CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.cs"), parseOptions, path: "Stunt.cs", encoding: Encoding.UTF8),
                    CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.CompiledFactory.cs"), parseOptions, path: "Stunt.CompiledFactory.cs", encoding: Encoding.UTF8),
                    CSharpSyntaxTree.ParseText(Source, parseOptions, path: "ProceedAround.cs", encoding: Encoding.UTF8),
                },
                metadata,
                args.CompilationOptions.WithCryptoKeyFile(null).WithOutputKind(OutputKind.DynamicallyLinkedLibrary));

            GeneratorDriver driver = CSharpGeneratorDriver.Create(
                generators: new[] { new StuntGenerator().AsSourceGenerator() },
                parseOptions: parseOptions,
                optionsProvider: EditorConfigOptionsProvider.Create(Directory.EnumerateFiles(
                    Path.Combine(ThisAssembly.Project.MSBuildProjectDirectory, ThisAssembly.Project.IntermediateOutputPath),
                    "*.editorconfig", SearchOption.TopDirectoryOnly)));
            driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var diagnostics);

            Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
            var errors = updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(e => e.ToString())));

            return updated.Emit();
        }
    }
}
