using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Stunts;

[assembly: Stunt<ISet<Guid>>]

var recording = new RecordingBehavior();
// The first Stunts call of the process: a new builder registers the factory of this assembly too.
var builder = new StuntBuilder().AddBehavior(recording).AddBehavior(new DefaultValueBehavior());
var sample = builder.Build<ISample, IDisposable>();
Check(sample.Add(1, 2) == 0, "Interface interception");

// No InternalsVisibleTo in the referenced project. Calls from its original code must reach the overrides.
var counter = Stunt.For<Contracts.Counter>()
    .AddBehavior((call, next) => call.MethodBase.Name switch
    {
        nameof(Contracts.Counter.Read) => call.CreateValueReturn(40),
        "get_Value" => call.CreateValueReturn(2),
        "Offset" => call.CreateValueReturn(0),
        _ => next(call)
    }).ToObject();
Check(counter.Total() == 42, "Internal virtual method and property");
var internalCounter = builder.Build<Contracts.ICounter>();
internalCounter.Count = 1;
Check(internalCounter.Read() == 0 && internalCounter.Count == 0, "Internal interface and setter");
sample.Split(out var number, out var names);
Check(number == 0 && names.Length == 0, "Output defaults");
Check(await sample.Load() == 0, "Task<int> defaults");
var tuple = await sample.Read();
Check(tuple.Item1 == 0 && tuple.Item2.Length == 0, "ValueTask tuple defaults");
Check(!sample.Items().Any(), "Enumerable defaults");
var streamObserver = new StreamCompletion();
ISample streams = Stunt.For<ISample>()
    .AddBehavior((call, next) => call.ProceedStream(next, streamObserver))
    .AddBehavior(new DefaultValueBehavior())
    .ToObject();
await foreach (var item in streams.Stream())
    throw new InvalidOperationException($"Unexpected stream item: {item}");
Check(streamObserver.Completed, "Typed async stream interception and empty default");
Check(sample.Grid().Length == 0, "Multidimensional array defaults");
Check(sample.Jagged().Length == 0, "Jagged array defaults");
try
{
    sample.Untyped();
    throw new InvalidOperationException("Untyped array defaults were silently accepted");
}
catch (ArgumentException error)
{
    Check(error.Message == "type", "Untyped array defaults preserve existing errors");
}
Check(sample.Optional() == null, "Nullable defaults");
Check(sample.Value().Value == 13, "Struct constructor defaults");
Check(sample.Required().Id == 0, "Required-member struct defaults");
Check(sample.Location() == 0, "Ref-return defaults");
var input = 9;
Check(sample.Bump(ref input, out var output) == 0 && input == 9 && output == 0, "Mixed ref/output defaults");
Check(sample.Many(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17) == 0, "Long-signature metadata");
Check(Stunt.Builder().AddBehavior(recording).Build<ISample, IDisposable>().Default() == 7, "Default interface implementation");
((IDisposable)sample).Dispose();
Stunt.Get(sample).AddBehavior(recording);

var reference = Stunt.For<Greeter>();
reference.AddBehavior((invocation, next) => invocation.MethodBase.Name == nameof(Greeter.Name)
    ? invocation.CreateValueReturn("intercepted")
    : next(invocation));
var greeter = reference.ToObject();
Check(greeter.Seen == "intercepted", "Constructor interception");
// Nullable is enabled and warnings are errors: a null constructor argument must not warn (CS8625).
Check(Stunt.Of<Named>(null, "value").Value == "value", "Null constructor argument");
var buffer = Stunt.Builder().AddBehavior(recording).Build<Buffer>();
#if NET9_0_OR_GREATER
Check(buffer.First(new[] { 9 }.AsSpan()) == 9, "Ref-struct interception");
#endif
CheckPointer(buffer);

var calculate = Stunt.For<Func<int, int>>(value => value + 1);
calculate.AddBehavior(recording);
Check(calculate.ToObject()(41) == 42, "Delegate binding");
Check(recording.Invocations.Count > 0, "Invocation metadata");

var forwardedDelegate = Stunt.For<Func<int, int>>()
    .AddBehavior(new TargetBehavior((Func<int, int>)(x => x * 3)))
    .ToObject();
Check(forwardedDelegate(14) == 42, "Delegate sole TargetBehavior without implementation");

var interceptedForwardedDelegate = Stunt.For<Func<int, int>>()
    .AddBehavior(recording)
    .AddBehavior(new TargetBehavior((Func<int, int>)(x => x * 3)))
    .ToObject();
Check(interceptedForwardedDelegate(14) == 42, "Delegate intercepted TargetBehavior without implementation");

var mixedLookup = Stunt.For<ISample, IDisposable>()
    .AddBehavior(
        static (call, _) => call.CreateValueReturn(true, 99),
        appliesTo: static call => call.MethodBase.Name == nameof(ISample.TryLookup))
    .ToObject();
var lookupSeed = 5;
Check(mixedLookup.TryLookup("k", in lookupSeed, out var lookupValue) && lookupValue == 99, "Mixed-signature output-only CreateValueReturn");

IDictionary<string, int> dictionary = builder.Build<IDictionary<string, int>>();
Check(dictionary.Count == 0, "Closed generic stunt");
Check(CreateDictionary<long, string>().Count == 0, "Generic wrapper closed at its call site");
Check(new CompiledStuntFactory().CreateStunt(typeof(ISample).Assembly, typeof(ISet<Guid>), Type.EmptyTypes, Array.Empty<object>()) is IStunt, "Assembly-registered stunt");

MethodInfo? captured = null;
Catalog CreateCatalog() => Stunt.For<Catalog>().AddBehavior((call, next) =>
{
    var method = (MethodInfo)call.MethodBase;
    Check(call.ContractType == typeof(Catalog) && method.DeclaringType == call.Target.GetType(), "Generic override identity");
    Check(method.GetGenericArguments().Single() == typeof(string) &&
        method.GetParameters().Single().ParameterType == typeof(string), "Closed generic override");
    if (method.Name == nameof(Catalog.Count))
        return next(call);

    Check(method.ReturnType == typeof(string), "Closed generic return type");
    captured ??= method;
    Check(ReferenceEquals(captured, method), "Same closed method across stunts");
    return call.CreateValueReturn(call.Arguments.Get<string>("value").ToUpperInvariant());
}, AppliesTo.Methods).ToObject();
Check(CreateCatalog().Read("one") == "ONE" && CreateCatalog().Read("two") == "TWO", "Protected generic dispatch");
Check(CreateCatalog().Count("one") == 1, "Virtual generic base call");

IGeneric generic = Stunt.For<IGeneric>().AddBehavior((call, next) =>
{
    var value = call.Arguments.Get<object>(0);
    Check(call.ContractType == typeof(IGeneric) && call.MethodBase.GetGenericArguments().Single() == value.GetType(),
        "Generic interface method metadata");
    return call.CreateValueReturn(value);
}, AppliesTo.Methods).ToObject();
Check(generic.Echo(42) == 42 && generic.Echo("aot") == "aot", "Distinct generic instantiations");

var defaults = new DefaultValueProvider();
defaults.Register<int>(() => 3);
var configured = Stunt.For<ISample, IDisposable>().AddBehavior(new DefaultValueBehavior(defaults)).ToObject();
Check(await configured.Load() == 3, "Custom typed defaults");
Check(defaults.Unregister(typeof(Task<>)) && configured.Load() == null, "Unregistered generic defaults");
Check(!defaults.Unregister(typeof(Task<>)), "Repeated unregistration");

defaults.Register<string[]>(() => new[] { "aot" });
configured.Split(out _, out var registeredNames);
Check(registeredNames.Length == 1 && registeredNames[0] == "aot", "Exact array default registration");
Check(configured.Grid().Length == 0, "Unregistered array type keeps Array family default");
Check(defaults.Unregister<string[]>(), "Unregister exact array default");
configured.Split(out _, out var restoredNames);
Check(restoredNames is { Length: 0 }, "Unregistering exact array restores Array family default");

var fallback = Stunt.For<ISample, IDisposable>().AddBehavior(new DefaultValueBehavior(new CustomDefaults())).ToObject();
Check(await fallback.Load() == 11, "Virtual default provider fallback");

var swallowed = Stunt.For<ISample, IDisposable>()
    .AddBehavior(new ExceptionMappingBehavior(static _ => null, swallow: true))
    .ToObject();
Check(swallowed.Value().Value == 13, "Swallowed struct uses the generated default");
Check(swallowed.Grid().Length == 0, "Swallowed array uses the generated default");
Check(await swallowed.Load() == 0, "Swallowed task uses the generated default");

var supplied = new DefaultValueProvider();
supplied.Register<int>(() => 4);
var mappedDefaults = Stunt.For<ISample, IDisposable>()
    .AddBehavior(new ExceptionMappingBehavior(static _ => null, swallow: true, supplied))
    .ToObject();
Check(mappedDefaults.Add(1, 2) == 4, "Swallowed call uses the supplied default provider");

try
{
    Stunt.For<ISample, IDisposable>()
        .AddBehavior(new ExceptionMappingBehavior(exception => new InvalidOperationException("mapped", exception)))
        .ToObject()
        .Add(1, 2);
    throw new InvalidOperationException("Mapped exception was swallowed");
}
catch (InvalidOperationException error) when (error.Message == "mapped")
{
    Check(error.InnerException is NotImplementedException, "Mapped exception keeps the original inner");
}

var noDefaults = new DefaultValueProvider(false);
Check(noDefaults.GetDefault<(int, string[])>().Item2 == null, "Disabled default factories");

try
{
    new CompiledStuntFactory().CreateStunt(typeof(ISample).Assembly, typeof(IDictionary<long, byte>), Type.EmptyTypes, Array.Empty<object>());
    throw new InvalidOperationException("An unregistered stunt was accepted");
}
catch (NotSupportedException error)
{
    Check(error.Message.Contains("[assembly: Stunt<System.Collections.Generic.IDictionary<long, byte>>]"), "Unregistered stunt explanation");
}

using var cts = new CancellationTokenSource();
cts.Cancel();
var canceledToken = cts.Token;
Check(ProceedOutcome.FromCanceled().IsCanceled, "ProceedOutcome.FromCanceled sets IsCanceled");

var canceledWithToken = Stunt.For<IAsyncAotSample>()
    .AddBehavior(new ExceptionMappingBehavior(static _ => null))
    .AddBehavior((call, _) => call.MethodBase.Name switch
    {
        nameof(IAsyncAotSample.RunAsync) => call.CreateValueReturn(Task.FromCanceled(canceledToken)),
        nameof(IAsyncAotSample.CountAsync) => call.CreateValueReturn(Task.FromCanceled<int>(canceledToken)),
        nameof(IAsyncAotSample.FlushAsync) => call.CreateValueReturn(ValueTask.FromCanceled(canceledToken)),
        nameof(IAsyncAotSample.MeasureAsync) => call.CreateValueReturn(ValueTask.FromCanceled<int>(canceledToken)),
        _ => call.CreateReturn()
    }, static call => !call.MethodBase.IsConstructor)
    .ToObject();

await CheckCanceledAsync(canceledWithToken.RunAsync(), canceledToken, "AOT Task canceled with token");
await CheckCanceledAsync(canceledWithToken.CountAsync(), canceledToken, "AOT Task<int> canceled with token");
await CheckCanceledAsync(canceledWithToken.FlushAsync().AsTask(), canceledToken, "AOT ValueTask canceled with token");
await CheckCanceledAsync(canceledWithToken.MeasureAsync().AsTask(), canceledToken, "AOT ValueTask<int> canceled with token");

var canceledViaRegistry = Stunt.For<IAsyncAotSample>()
    .AddBehavior(new ExceptionMappingBehavior(static _ => null))
    .AddBehavior(static (call, _) => call.MethodBase.Name switch
    {
        nameof(IAsyncAotSample.RunAsync) => call.CreateValueReturn(AsyncRegistry.FromCanceled(typeof(Task))),
        nameof(IAsyncAotSample.CountAsync) => call.CreateValueReturn(AsyncRegistry.FromCanceled(typeof(Task<int>))),
        nameof(IAsyncAotSample.FlushAsync) => call.CreateValueReturn(AsyncRegistry.FromOutcome(typeof(ValueTask), ProceedOutcome.FromCanceled())),
        nameof(IAsyncAotSample.MeasureAsync) => call.CreateValueReturn(AsyncRegistry.FromOutcome(typeof(ValueTask<int>), ProceedOutcome.FromCanceled())),
        _ => call.CreateReturn()
    }, static call => !call.MethodBase.IsConstructor)
    .ToObject();

await CheckCanceledAsync(canceledViaRegistry.RunAsync(), CancellationToken.None, "AOT Task canceled via AsyncRegistry.FromCanceled");
await CheckCanceledAsync(canceledViaRegistry.CountAsync(), CancellationToken.None, "AOT Task<int> canceled via AsyncRegistry.FromCanceled");
await CheckCanceledAsync(canceledViaRegistry.FlushAsync().AsTask(), CancellationToken.None, "AOT ValueTask canceled via ProceedOutcome.FromCanceled");
await CheckCanceledAsync(canceledViaRegistry.MeasureAsync().AsTask(), CancellationToken.None, "AOT ValueTask<int> canceled via ProceedOutcome.FromCanceled");

var canceledFromProceed = Stunt.For<IAsyncAotSample>()
    .AddBehavior(new ExceptionMappingBehavior(static _ => null))
    .AddBehavior(static (call, next) => call.Proceed(next, static (_, _) => new ValueTask<ProceedOutcome>(ProceedOutcome.FromCanceled())),
        static call => !call.MethodBase.IsConstructor)
    .AddBehavior(new DefaultValueBehavior())
    .ToObject();

await CheckCanceledAsync(canceledFromProceed.RunAsync(), CancellationToken.None, "AOT Task ProceedOutcome.FromCanceled");
await CheckCanceledAsync(canceledFromProceed.CountAsync(), CancellationToken.None, "AOT Task<int> ProceedOutcome.FromCanceled");
await CheckCanceledAsync(canceledFromProceed.FlushAsync().AsTask(), CancellationToken.None, "AOT ValueTask ProceedOutcome.FromCanceled");
await CheckCanceledAsync(canceledFromProceed.MeasureAsync().AsTask(), CancellationToken.None, "AOT ValueTask<int> ProceedOutcome.FromCanceled");

var faultedOce = new OperationCanceledException("aot-fault", canceledToken);
var faultedAsync = Stunt.For<IAsyncAotSample>()
    .AddBehavior(new ExceptionMappingBehavior(static _ => null))
    .AddBehavior((call, _) => call.MethodBase.Name switch
    {
        nameof(IAsyncAotSample.RunAsync) => call.CreateValueReturn(Task.FromException(faultedOce)),
        nameof(IAsyncAotSample.CountAsync) => call.CreateValueReturn(Task.FromException<int>(faultedOce)),
        nameof(IAsyncAotSample.FlushAsync) => call.CreateValueReturn(ValueTask.FromException(faultedOce)),
        nameof(IAsyncAotSample.MeasureAsync) => call.CreateValueReturn(ValueTask.FromException<int>(faultedOce)),
        _ => call.CreateReturn()
    }, static call => !call.MethodBase.IsConstructor)
    .ToObject();

await CheckFaultedOceAsync(faultedAsync.RunAsync(), faultedOce, "AOT Task faulted OCE");
await CheckFaultedOceAsync(faultedAsync.CountAsync(), faultedOce, "AOT Task<int> faulted OCE");
await CheckFaultedOceAsync(faultedAsync.FlushAsync().AsTask(), faultedOce, "AOT ValueTask faulted OCE");
await CheckFaultedOceAsync(faultedAsync.MeasureAsync().AsTask(), faultedOce, "AOT ValueTask<int> faulted OCE");

var aroundTaskTarget = new AroundTarget();
var aroundTaskGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
using var aroundTaskCts1 = new CancellationTokenSource();
using var aroundTaskCts2 = new CancellationTokenSource();
var aroundTaskProxy = Stunt.For<IAroundSample>()
    .AddBehavior((call, next) => call.ProceedAround(next, async attempt =>
    {
        await aroundTaskGate.Task;
        var first = await attempt(aroundTaskCts1.Token);
        return first.Exception != null ? await attempt(aroundTaskCts2.Token) : first;
    }), AppliesTo.Awaitables)
    .AddBehavior(new TargetBehavior(aroundTaskTarget))
    .ToObject();

var aroundPendingTask = aroundTaskProxy.ComputeAsync(10, CancellationToken.None);
Check(!aroundPendingTask.IsCompleted && aroundTaskTarget.Attempts == 0, "ProceedAround awaits before Task<T> attempt");
aroundTaskGate.SetResult();
Check(await aroundPendingTask == 12, "ProceedAround retries failed Task<T> attempt");
Check(
    aroundTaskTarget.SeenTokens.Count == 2 &&
    aroundTaskTarget.SeenTokens[0] == aroundTaskCts1.Token &&
    aroundTaskTarget.SeenTokens[1] == aroundTaskCts2.Token,
    "ProceedAround replaces CancellationToken on Task<T>");

var aroundValueTarget = new AroundTarget();
var aroundValueGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
using var aroundValueCts1 = new CancellationTokenSource();
using var aroundValueCts2 = new CancellationTokenSource();
var aroundValueProxy = Stunt.For<IAroundSample>()
    .AddBehavior((call, next) => call.ProceedAround(next, async attempt =>
    {
        await aroundValueGate.Task;
        var first = await attempt(aroundValueCts1.Token);
        return first.Exception != null ? await attempt(aroundValueCts2.Token) : first;
    }), AppliesTo.Awaitables)
    .AddBehavior(new TargetBehavior(aroundValueTarget))
    .ToObject();

var aroundPendingValue = aroundValueProxy.MeasureAsync(20, CancellationToken.None);
Check(!aroundPendingValue.IsCompleted && aroundValueTarget.Attempts == 0, "ProceedAround awaits before ValueTask<T> attempt");
aroundValueGate.SetResult();
Check(await aroundPendingValue == 22, "ProceedAround retries failed ValueTask<T> attempt");
Check(
    aroundValueTarget.SeenTokens.Count == 2 &&
    aroundValueTarget.SeenTokens[0] == aroundValueCts1.Token &&
    aroundValueTarget.SeenTokens[1] == aroundValueCts2.Token,
    "ProceedAround replaces CancellationToken on ValueTask<T>");

var auditMixinCreated = false;
var mixedAccount = Stunt.Builder()
    .Mixin<IAccountMixin>(new AccountMixinTarget("acct-1"))
    .Mixin<IAuditMixin>(() =>
    {
        auditMixinCreated = true;
        return new AuditMixinTarget();
    })
    .Build<IAccountMixin, IAuditMixin>();
Check(!auditMixinCreated, "StuntBuilder.Mixin defers lazy mixin factory");
Check(mixedAccount.AccountId == "acct-1" && mixedAccount.Balance() == 100 && !auditMixinCreated,
    "StuntBuilder.Mixin routes primary interface by ContractType");
var mixedAudit = (IAuditMixin)mixedAccount;
mixedAudit.Record("created");
Check(auditMixinCreated && mixedAudit.LastEntry == "created", "StuntBuilder.Mixin routes mixin interface by ContractType");

var collidingMixins = Stunt.For<ILeftRoute, IRightRoute>()
    .AddBehavior(new MixinBehavior<ILeftRoute>(new LeftRouteTarget()))
    .AddBehavior(new MixinBehavior<IRightRoute>(new RightRouteTarget()))
    .ToObject();
Check(collidingMixins.Route() == "left" && ((IRightRoute)collidingMixins).Route() == "right",
    "MixinBehavior routes colliding contracts by ContractType");

IAccountMixin? activeRoute = new AccountMixinTarget("v1");
var routedAccount = Stunt.For<IAccountMixin>()
    .AddBehavior(TargetBehavior.Route(_ => activeRoute))
    .AddBehavior(new DefaultValueBehavior())
    .ToObject();
Check(routedAccount.AccountId == "v1", "TargetBehavior.Route forwards to initial target");
activeRoute = new AccountMixinTarget("v2");
Check(routedAccount.AccountId == "v2", "TargetBehavior.Route hot-swaps target");
activeRoute = null;
Check(routedAccount.AccountId == null, "TargetBehavior.Route null falls through");

var borrowedTarget = new BorrowedTarget();
var borrowed = Stunt.For<IBorrowedService, IDisposable>()
    .AddBehavior(TargetBehavior.Borrowed(borrowedTarget))
    .ToObject();
Check(borrowed.Ping() == "pong", "TargetBehavior.Borrowed forwards non-dispose call");
((IDisposable)borrowed).Dispose();
Check(borrowedTarget.Disposes == 0, "TargetBehavior.Borrowed consumes parameterless Dispose");

var methodScopeHits = new RecordingBehavior();
var propertyScopeHits = new RecordingBehavior();
var contractScopeHits = new RecordingBehavior();
var attributeScopeHits = new RecordingBehavior();
var scoped = Stunt.For<IScopedPrimary, IScopedSecondary>()
    .AddBehavior(methodScopeHits.When(AppliesTo.Methods))
    .AddBehavior(propertyScopeHits.When(AppliesTo.Properties))
    .AddBehavior(contractScopeHits.When(AppliesTo.Contract<IScopedPrimary>()))
    .AddBehavior(attributeScopeHits.When(AppliesTo.Attribute<AotScopedAttribute>()))
    .AddBehavior(new DefaultValueBehavior())
    .ToObject();

scoped.TaggedMethod();
scoped.UntaggedMethod();
scoped.TaggedProperty = 42;
_ = scoped.TaggedProperty;
scoped.UntaggedProperty = 7;
_ = scoped.UntaggedProperty;
((IScopedSecondary)scoped).SecondaryMethod();

Check(
    methodScopeHits.Invocations.Count == 3 &&
    methodScopeHits.Invocations.All(r => r.Invocation.MethodBase.Name is nameof(IScopedPrimary.TaggedMethod) or nameof(IScopedPrimary.UntaggedMethod) or nameof(IScopedSecondary.SecondaryMethod)),
    "When AppliesTo.Methods matches only methods");
Check(
    propertyScopeHits.Invocations.Count == 4 &&
    propertyScopeHits.Invocations.All(r => r.Invocation.MethodBase.Name is "set_TaggedProperty" or "get_TaggedProperty" or "set_UntaggedProperty" or "get_UntaggedProperty"),
    "When AppliesTo.Properties matches only property accessors");
Check(
    contractScopeHits.Invocations.Count == 6 &&
    contractScopeHits.Invocations.All(r => r.Invocation.ContractType == typeof(IScopedPrimary)),
    "When AppliesTo.Contract<T> matches only target contract");
Check(
    attributeScopeHits.Invocations.Count == 3 &&
    attributeScopeHits.Invocations.Select(r => r.Invocation.MethodBase.Name).SequenceEqual(new[]
    {
        nameof(IScopedPrimary.TaggedMethod),
        "set_TaggedProperty",
        "get_TaggedProperty",
    }),
    "When AppliesTo.Attribute<T> matches method and property under trimming");

var ergonomic = Stunt.For<ErgonomicTarget>()
    .AddBehavior((call, next) =>
    {
        call.Context["ergonomic"] = "yes";
        var changed = call.WithArguments(args => args.Set("input", 10));
        var result = next(changed).WithReturnValue(false);
        Check(call.Arguments.Get<int>("input") == 3, "WithArguments does not mutate original invocation");
        Check(Equals(result.Context["ergonomic"], "yes"), "WithArguments and WithReturnValue preserve Context");
        return result;
    }, AppliesTo.Methods)
    .ToObject();
Check(!ergonomic.TryCompute(3, out var ergonomicDoubled) && ergonomicDoubled == 20, "WithArguments and WithReturnValue in one behavior");

var services = new ServiceCollection();
var disposal = new Disposal();
services.AddSingleton(disposal);
services.AddScoped<IOrders, Orders>();
services.Decorate<IOrders>(stunt => stunt.AddBehavior<RecordingBehavior>());
services.AddKeyedSingleton<IOrders, KeyedOrders>("west");
services.DecorateKeyed<IOrders>("west", _ => { });
services.AddStunt<IInventory>(ServiceLifetime.Transient, stunt =>
    stunt.AddBehavior((call, next) => call.CreateValueReturn(42)));
await using (var provider = services.BuildServiceProvider())
{
    await using (var scope = provider.CreateAsyncScope())
    {
        var orders = scope.ServiceProvider.GetRequiredService<IOrders>();
        Check(orders is IStunt && orders.Region() == "local", "Decorated service");
        Check(provider.GetRequiredKeyedService<IOrders>("west").Region() == "west", "Service key");
        Check(provider.GetRequiredService<IInventory>().Count() == 42, "Targetless service");
    }
    Check(disposal.Scoped == 1 && disposal.Singleton == 0, "Scoped service disposal");
}
Check(disposal.Singleton == 1, "Singleton service disposal");

Console.WriteLine("Native AOT stunt scenarios passed.");

static void Check(bool condition, string scenario)
{
    if (!condition)
        throw new InvalidOperationException(scenario);
}

static async Task CheckCanceledAsync(Task task, CancellationToken expectedToken, string scenario)
{
    try
    {
        await task;
        throw new InvalidOperationException(scenario + " did not cancel");
    }
    catch (OperationCanceledException error)
    {
        Check(task.IsCanceled && !task.IsFaulted, scenario + " status");
        Check(error.CancellationToken == expectedToken, scenario + " token");
    }
}

static async Task CheckFaultedOceAsync(Task task, OperationCanceledException expected, string scenario)
{
    try
    {
        await task;
        throw new InvalidOperationException(scenario + " did not fault");
    }
    catch (OperationCanceledException error)
    {
        Check(task.IsFaulted && !task.IsCanceled, scenario + " status");
        Check(ReferenceEquals(expected, error), scenario + " exception identity");
    }
}

static unsafe void CheckPointer(Buffer buffer)
{
    var value = 9;
    Check(buffer.Read(&value) == 9, "Pointer interception");
}

[StuntGenerator]
static IDictionary<TKey, TValue> CreateDictionary<TKey, TValue>() where TKey : notnull
    => Stunt.Builder().AddBehavior(new DefaultValueBehavior()).Build<IDictionary<TKey, TValue>>();

public abstract class Catalog
{
    public T Read<T>(T value) where T : class => Convert(value);
    protected abstract T Convert<T>(T value) where T : class;
    public virtual int Count<T>(T value) => 1;
}

public interface IGeneric
{
    T Echo<T>(T value);
}

public interface ISample
{
    int Add(int x, int y);
    void Split(out int number, out string[] names);
    Task<int> Load();
    ValueTask<(int, string[])> Read();
    IEnumerable<int> Items();
    IAsyncEnumerable<Guid> Stream();
    int[,] Grid();
    int[][] Jagged();
    Array Untyped();
    int? Optional();
    SampleValue Value();
    RequiredSample Required();
    bool TryLookup(string key, in int seed, out int value);
    ref int Location();
    int Bump(ref int input, out int output);
    int Many(int a, int b, int c, int d, int e, int f, int g, int h, int i, int j, int k, int l, int m, int n, int o, int p, int q);
    int Default() => 7;
}

sealed class StreamCompletion : AsyncStreamInterceptor
{
    public bool Completed { get; private set; }

    public override ValueTask<StreamOutcome> OnCompletedAsync(IMethodInvocation invocation, StreamOutcome outcome)
    {
        Completed = outcome.IsCompleted && outcome.Exception == null && outcome.Count == 0;
        return new(outcome);
    }
}

public class Greeter
{
    public Greeter() => Seen = Name();
    public string Seen { get; }
    public virtual string Name() => "base";
}

public class Named
{
    public Named(string? name, string value) => (Name, Value) = (name, value);
    public string? Name { get; }
    public string Value { get; }
    public virtual string Describe() => Name + Value;
}

public struct SampleValue
{
    public SampleValue() => Value = 13;
    public int Value { get; }
}

public struct RequiredSample
{
    public required int Id { get; init; }
}

public interface IAsyncAotSample
{
    Task RunAsync();
    Task<int> CountAsync();
    ValueTask FlushAsync();
    ValueTask<int> MeasureAsync();
}

public class Buffer
{
#if NET9_0_OR_GREATER
    public virtual int First(Span<int> values) => values[0];
#endif
    public virtual unsafe int Read(int* value) => *value;
}

public interface IOrders
{
    string Region();
}

public interface IInventory
{
    int Count();
}

sealed class Disposal
{
    public int Scoped;
    public int Singleton;
}

sealed class Orders(Disposal disposal) : IOrders, IDisposable
{
    public string Region() => "local";
    public void Dispose() => disposal.Scoped++;
}

sealed class KeyedOrders([ServiceKey] string key, Disposal disposal) : IOrders, IAsyncDisposable
{
    public string Region() => key;

    public ValueTask DisposeAsync()
    {
        disposal.Singleton++;
        return default;
    }
}

public interface IAroundSample
{
    Task<int> ComputeAsync(int seed, CancellationToken cancellationToken);
    ValueTask<int> MeasureAsync(int seed, CancellationToken cancellationToken);
}

sealed class AroundTarget : IAroundSample
{
    public int Attempts;
    public List<CancellationToken> SeenTokens { get; } = [];

    public Task<int> ComputeAsync(int seed, CancellationToken cancellationToken)
        => RunCoreAsync(seed, cancellationToken);

    public ValueTask<int> MeasureAsync(int seed, CancellationToken cancellationToken)
        => new(RunCoreAsync(seed, cancellationToken));

    async Task<int> RunCoreAsync(int seed, CancellationToken cancellationToken)
    {
        var attempt = Interlocked.Increment(ref Attempts);
        lock (SeenTokens)
            SeenTokens.Add(cancellationToken);

        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        if (attempt == 1)
            throw new InvalidOperationException("transient");

        return seed + attempt;
    }
}

public interface IAccountMixin
{
    string AccountId { get; }
    int Balance();
}

public interface IAuditMixin
{
    string? LastEntry { get; }
    void Record(string entry);
}

sealed class AccountMixinTarget(string accountId) : IAccountMixin
{
    public string AccountId { get; } = accountId;
    public int Balance() => 100;
}

sealed class AuditMixinTarget : IAuditMixin
{
    public string? LastEntry { get; private set; }
    public void Record(string entry) => LastEntry = entry;
}

public interface ILeftRoute
{
    string Route();
}

public interface IRightRoute
{
    string Route();
}

sealed class LeftRouteTarget : ILeftRoute
{
    public string Route() => "left";
}

sealed class RightRouteTarget : IRightRoute
{
    public string Route() => "right";
}

public interface IBorrowedService
{
    string Ping();
}

sealed class BorrowedTarget : IBorrowedService, IDisposable
{
    public int Disposes;
    public string Ping() => "pong";
    public void Dispose() => Disposes++;
}

[AttributeUsage(AttributeTargets.Method | AttributeTargets.Property)]
public sealed class AotScopedAttribute : Attribute { }

public interface IScopedPrimary
{
    [AotScoped]
    string TaggedMethod();

    string UntaggedMethod();

    [AotScoped]
    int TaggedProperty { get; set; }

    int UntaggedProperty { get; set; }
}

public interface IScopedSecondary
{
    string SecondaryMethod();
}

public class ErgonomicTarget
{
    public virtual bool TryCompute(int input, out int doubled)
    {
        doubled = input * 2;
        return input > 0;
    }
}

public class CustomDefaults : DefaultValueProvider
{
    protected override object? GetFallbackDefaultValue(Type type)
        => type == typeof(int) ? 11 : base.GetFallbackDefaultValue(type);
}
