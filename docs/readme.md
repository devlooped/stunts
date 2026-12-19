---
title: Home
layout: simple
og_type: website
---

<section class="stunts-hero">
  <div>
    <p class="stunts-eyebrow">Interception for .NET</p>
    <h1>Objects that pull any <span class="stunts-gradient-text">stunt</span> you choreograph.</h1>
    <p class="lead">
      Stunts generates proxies at compile time and lets you configure them in code with a pipeline of
      behaviors. Nothing is emitted at run time, so it runs everywhere .NET does: Native AOT, iOS devices
      and game consoles included.
    </p>
    <div class="d-flex gap-3 mt-4 flex-wrap">
      <a href="{{site.basepath}}/guide/" class="btn btn-primary btn-lg"><i class="bi bi-rocket-takeoff" aria-hidden="true"></i> Get started</a>
      <a href="{{site.basepath}}/api/" class="btn btn-outline-secondary btn-lg"><i class="bi bi-braces" aria-hidden="true"></i> API reference</a>
    </div>

```bash
dotnet add package Stunts
```

  </div>
  <div class="stunts-hero-art">
    <img src="{{site.basepath}}/images/hero.jpg" alt="The Stunts helmet" width="1024" height="1024">
  </div>
</section>

<h2 class="stunts-section-title">Create, choreograph, call</h2>
<p class="stunts-section-lead">
  A stunt implements the interface, class or delegate you ask for. Every call goes through its behaviors,
  in order, and any of them can answer, change the arguments, call the next one or throw.
</p>
<div class="stunts-tabs">
  <ul class="nav nav-tabs" role="tablist">
    <li class="nav-item" role="presentation">
      <button class="nav-link active" id="sample-tab-interface" data-bs-toggle="tab" data-bs-target="#sample-interface" type="button" role="tab" aria-controls="sample-interface" aria-selected="true">Interface</button>
    </li>
    <li class="nav-item" role="presentation">
      <button class="nav-link" id="sample-tab-class" data-bs-toggle="tab" data-bs-target="#sample-class" type="button" role="tab" aria-controls="sample-class" aria-selected="false">Class</button>
    </li>
    <li class="nav-item" role="presentation">
      <button class="nav-link" id="sample-tab-delegate" data-bs-toggle="tab" data-bs-target="#sample-delegate" type="button" role="tab" aria-controls="sample-delegate" aria-selected="false">Delegate</button>
    </li>
    <li class="nav-item" role="presentation">
      <button class="nav-link" id="sample-tab-builder" data-bs-toggle="tab" data-bs-target="#sample-builder" type="button" role="tab" aria-controls="sample-builder" aria-selected="false">Builder</button>
    </li>
  </ul>
  <div class="tab-content">
    <div class="tab-pane show active" id="sample-interface" role="tabpanel" aria-labelledby="sample-tab-interface" tabindex="0">

```csharp
var stunt = Stunt.For<ICalculator>();
ICalculator calc = stunt.ToObject();

stunt.AddBehavior(
    (call, next) => call.CreateValueReturn(call.Arguments.Get<int>("x") + call.Arguments.Get<int>("y")),
    appliesTo: call => call.MethodBase.Name == nameof(ICalculator.Add));

calc.Add(2, 3); // 5
```

</div>
    <div class="tab-pane" id="sample-class" role="tabpanel" aria-labelledby="sample-tab-class" tabindex="0">

```csharp
public class Greeter
{
    public virtual string Greet(string name) => $"Hello, {name}";
}

Greeter greeter = Stunt.For<Greeter>()
    .AddBehavior(
        // next runs the base implementation
        (call, next) => call.CreateValueReturn(next(call).ReturnValue + "!"),
        // the constructor is a call too: this behavior is for Greet only
        appliesTo: call => call.MethodBase.Name == nameof(Greeter.Greet))
    .ToObject();

greeter.Greet("world"); // "Hello, world!"
```

</div>
    <div class="tab-pane" id="sample-delegate" role="tabpanel" aria-labelledby="sample-tab-delegate" tabindex="0">

```csharp
var add = Stunt.For<Func<int, int, int>>((x, y) => x + y)
    .AddBehavior((call, next) =>
    {
        call.Arguments.Set(0, 10);
        return next(call);
    })
    .ToObject();

add(1, 2); // 12
```

</div>
    <div class="tab-pane" id="sample-builder" role="tabpanel" aria-labelledby="sample-tab-builder" tabindex="0">

```csharp
var recorder = new RecordingBehavior();
var builder = Stunt.Builder()
    .AddBehavior(recorder)
    .AddBehavior(new DefaultValueBehavior());

ICalculator calculator = builder.Build<ICalculator>();
IServiceProvider services = builder.Build<IServiceProvider>();

calculator.Add(2, 3);                   // 0, from DefaultValueBehavior
services.GetService(typeof(string));    // null
// recorder.Invocations has 4 calls, the constructor and the call of each stunt:
// one recorder for every stunt the builder built
```

</div>
  </div>
</div>

<h2 class="stunts-section-title">Scope, await, compose, inject</h2>
<p class="stunts-section-lead">
  The same pipeline covers what a proxy is used for in an application: a behavior for some members only,
  work awaited around a call or a stream, one object made of several implementations, and the services of
  a container.
</p>
<div class="stunts-tabs">
  <ul class="nav nav-tabs" role="tablist">
    <li class="nav-item" role="presentation">
      <button class="nav-link active" id="feature-tab-scoped" data-bs-toggle="tab" data-bs-target="#feature-scoped" type="button" role="tab" aria-controls="feature-scoped" aria-selected="true">Scoped</button>
    </li>
    <li class="nav-item" role="presentation">
      <button class="nav-link" id="feature-tab-async" data-bs-toggle="tab" data-bs-target="#feature-async" type="button" role="tab" aria-controls="feature-async" aria-selected="false">Async</button>
    </li>
    <li class="nav-item" role="presentation">
      <button class="nav-link" id="feature-tab-streams" data-bs-toggle="tab" data-bs-target="#feature-streams" type="button" role="tab" aria-controls="feature-streams" aria-selected="false">Streams</button>
    </li>
    <li class="nav-item" role="presentation">
      <button class="nav-link" id="feature-tab-mixins" data-bs-toggle="tab" data-bs-target="#feature-mixins" type="button" role="tab" aria-controls="feature-mixins" aria-selected="false">Mixins and targets</button>
    </li>
    <li class="nav-item" role="presentation">
      <button class="nav-link" id="feature-tab-di" data-bs-toggle="tab" data-bs-target="#feature-di" type="button" role="tab" aria-controls="feature-di" aria-selected="false">Microsoft DI</button>
    </li>
  </ul>
  <div class="tab-content">
    <div class="tab-pane show active" id="feature-scoped" role="tabpanel" aria-labelledby="feature-tab-scoped" tabindex="0">

```csharp
// The methods of ICatalog are cached, and every call but the constructor is recorded.
var reads = AppliesTo.Methods.And(AppliesTo.Contract<ICatalog>());
var recorder = new RecordingBehavior();

ICatalog catalog = Stunt.For<ICatalog, IDisposable>()
    .AddBehavior(recorder, AppliesTo.ExcludingConstructors)
    .AddBehavior(new CacheBehavior().When(reads))   // from Stunts.Extensions
    .AddBehavior(new DefaultValueBehavior())
    .ToObject();
```

</div>
    <div class="tab-pane" id="feature-async" role="tabpanel" aria-labelledby="feature-tab-async" tabindex="0">

```csharp
var limiter = new SemaphoreSlim(4);

IInventory inventory = Stunt.For<IInventory>()
    .AddBehavior((call, next) => call.ProceedAround(next, async attempt =>
    {
        await limiter.WaitAsync();      // before the call runs, without blocking the caller
        try
        {
            var outcome = await attempt();
            // once more, with the arguments the call started with
            return outcome.Exception is TimeoutException ? await attempt() : outcome;
        }
        finally
        {
            limiter.Release();
        }
    }), AppliesTo.Awaitables)
    .AddBehavior(new TargetBehavior(new InventoryClient()))
    .ToObject();
```

</div>
    <div class="tab-pane" id="feature-streams" role="tabpanel" aria-labelledby="feature-tab-streams" tabindex="0">

```csharp
// IAsyncEnumerable<Order> GetOrdersAsync(CancellationToken token):
// a timeout ends the stream after the orders already delivered.
sealed class EndOnTimeout : AsyncStreamInterceptor
{
    public override ValueTask<StreamOutcome> OnCompletedAsync(IMethodInvocation call, StreamOutcome outcome)
        => new(outcome.Exception is TimeoutException ? outcome.WithException(null) : outcome);
}

stunt.AddBehavior(
    (call, next) => call.ProceedStream(next, new EndOnTimeout()),
    AppliesTo.AsyncStreams);
```

</div>
    <div class="tab-pane" id="feature-mixins" role="tabpanel" aria-labelledby="feature-tab-mixins" tabindex="0">

```csharp
// One object from two implementations, with a recorder in front of both.
IAccount account = Stunt.Builder()
    .AddBehavior(new RecordingBehavior())
    .Mixin<IAccount>(new AccountService())
    .Mixin<IAuditable>(() => new AuditService())    // created on the first IAuditable call
    .Build<IAccount, IAuditable>();

account.Deposit(100);
var entries = ((IAuditable)account).Entries;

// Or one target, chosen for each call.
IAccount routed = Stunt.For<IAccount>()
    .AddBehavior(TargetBehavior.Route(call => useReplica ? replica : primary))
    .ToObject();
```

</div>
    <div class="tab-pane" id="feature-di" role="tabpanel" aria-labelledby="feature-tab-di" tabindex="0">

```csharp
services.AddScoped<IOrders, SealedOrders>();

// Every IOrders the container resolves runs these behaviors, then the SealedOrders it created.
services.Decorate<IOrders>(stunt => stunt
    .AddBehavior<AuditBehavior>()                   // resolved or created by the container
    .AddBehavior(new CacheBehavior().When(AppliesTo.Methods)));

// A service without an implementation: its behaviors answer the calls.
services.AddStunt<IInventoryClient>(ServiceLifetime.Singleton, stunt => stunt
    .AddBehavior<RpcChannelBehavior>());
```

</div>
  </div>
</div>

<h2 class="stunts-section-title">What you get</h2>
<div class="stunts-cards">
  <a class="stunts-card" href="{{site.basepath}}/guide/generation/">
    <span class="stunts-card-title"><i class="bi bi-cpu" aria-hidden="true"></i>Compile-time proxies</span>
    <span class="stunts-card-note">A Roslyn source generator writes the proxy for each type you create a stunt of, and caches it between builds.</span>
  </a>
  <a class="stunts-card" href="{{site.basepath}}/guide/aot/">
    <span class="stunts-card-title"><i class="bi bi-lightning-charge" aria-hidden="true"></i>Native AOT ready</span>
    <span class="stunts-card-note">Stunts are created without reflection, from typed constructors a module initializer registers.</span>
  </a>
  <a class="stunts-card" href="{{site.basepath}}/guide/behaviors/">
    <span class="stunts-card-title"><i class="bi bi-diagram-3" aria-hidden="true"></i>Behavior pipeline</span>
    <span class="stunts-card-note">A chain of responsibility you configure with lambdas or reusable IStuntBehavior classes.</span>
  </a>
  <a class="stunts-card" href="{{site.basepath}}/guide/behaviors/#scoping-behaviors">
    <span class="stunts-card-title"><i class="bi bi-funnel" aria-hidden="true"></i>Scoped behaviors</span>
    <span class="stunts-card-note">Limit any behavior to methods, properties, events, awaitables, a contract or an attribute with When and AppliesTo.</span>
  </a>
  <a class="stunts-card" href="{{site.basepath}}/guide/behaviors/#asynchronous-members">
    <span class="stunts-card-title"><i class="bi bi-hourglass-split" aria-hidden="true"></i>Async and streams</span>
    <span class="stunts-card-note">Act on the settled result of a Task, await before each attempt, retry it, and intercept IAsyncEnumerable&lt;T&gt; step by step.</span>
  </a>
  <a class="stunts-card" href="{{site.basepath}}/guide/built-in/">
    <span class="stunts-card-title"><i class="bi bi-boxes" aria-hidden="true"></i>Built-in behaviors</span>
    <span class="stunts-card-note">Default values, equality, recording, exception mapping, property change notifications, forwarding and mixins.</span>
  </a>
  <a class="stunts-card" href="{{site.basepath}}/guide/creating/#composing-mixins">
    <span class="stunts-card-title"><i class="bi bi-puzzle" aria-hidden="true"></i>Mixins and targets</span>
    <span class="stunts-card-note">Build one object from several implementations, forward to a target created on first use, or choose it for each call.</span>
  </a>
  <a class="stunts-card" href="{{site.basepath}}/guide/extensions/">
    <span class="stunts-card-title"><i class="bi bi-plug" aria-hidden="true"></i>Production behaviors</span>
    <span class="stunts-card-note">Logging, metrics and tracing, caching, synchronization, data annotations and guards, in Stunts.Extensions.</span>
  </a>
  <a class="stunts-card" href="{{site.basepath}}/guide/dependency-injection/">
    <span class="stunts-card-title"><i class="bi bi-diagram-2" aria-hidden="true"></i>Microsoft DI</span>
    <span class="stunts-card-note">Decorate the services of a container with behaviors, keyed ones included, or register a service that behaviors implement.</span>
  </a>
  <a class="stunts-card" href="{{site.basepath}}/guide/factories/">
    <span class="stunts-card-title"><i class="bi bi-tools" aria-hidden="true"></i>Your own API</span>
    <span class="stunts-card-note">Mark a factory with [StuntGenerator] and the generator follows it, generic wrappers included.</span>
  </a>
  <a class="stunts-card" href="{{site.basepath}}/guide/diagnostics/">
    <span class="stunts-card-title"><i class="bi bi-exclamation-triangle" aria-hidden="true"></i>Errors at build time</span>
    <span class="stunts-card-note">Analyzers report what cannot be proxied at the call that asks for it, before anything runs.</span>
  </a>
  <a class="stunts-card" href="{{site.basepath}}/guide/debugging/">
    <span class="stunts-card-title"><i class="bi bi-bug" aria-hidden="true"></i>Debugger friendly</span>
    <span class="stunts-card-note">Behaviors, invocations and results show up concisely in the debugger.</span>
  </a>
</div>

<h2 class="stunts-section-title">Packages</h2>
<p class="stunts-section-lead">
  <code>Stunts</code> is all most projects need. The others add behaviors, integrate Microsoft DI or switch to run-time proxies.
</p>
<div class="stunts-cards">
  <a class="stunts-card" href="https://www.nuget.org/packages/Stunts">
    <span class="stunts-card-title"><i class="bi bi-box-seam" aria-hidden="true"></i>Stunts</span>
    <span class="stunts-card-package">dotnet add package Stunts</span>
    <span class="stunts-card-note">The runtime, the Stunt factory API, the source generator and the analyzers.</span>
  </a>
  <a class="stunts-card" href="https://www.nuget.org/packages/Stunts.Extensions">
    <span class="stunts-card-title"><i class="bi bi-plug" aria-hidden="true"></i>Stunts.Extensions</span>
    <span class="stunts-card-package">dotnet add package Stunts.Extensions</span>
    <span class="stunts-card-note">Observability, caching, synchronization, data annotation and guard behaviors.</span>
  </a>
  <a class="stunts-card" href="https://www.nuget.org/packages/Stunts.DependencyInjection">
    <span class="stunts-card-title"><i class="bi bi-diagram-2" aria-hidden="true"></i>Stunts.DependencyInjection</span>
    <span class="stunts-card-package">dotnet add package Stunts.DependencyInjection</span>
    <span class="stunts-card-note">Decorate Microsoft DI services and register targetless proxies.</span>
  </a>
  <a class="stunts-card" href="https://www.nuget.org/packages/Stunts.DynamicProxy">
    <span class="stunts-card-title"><i class="bi bi-arrow-repeat" aria-hidden="true"></i>Stunts.DynamicProxy</span>
    <span class="stunts-card-package">dotnet add package Stunts.DynamicProxy</span>
    <span class="stunts-card-note">Run-time proxies on Castle.Core, for Visual Basic and projects without compile-time stunts.</span>
  </a>
</div>

<p class="stunts-section-lead mt-5">
  The name comes from <a href="http://xunitpatterns.com/Test%20Double.html">test doubles</a>, which in turn
  come from the <a href="https://en.wikipedia.org/wiki/Stunt_double">stunt doubles</a> of film making.
  Stunts provides the low-level building blocks; higher-level APIs, such as mocking libraries, are built on top.
</p>
<p class="stunts-section-lead">
  Stunts is open source under the <a href="https://github.com/devlooped/stunts/blob/main/license.txt">MIT license</a>.
  Its use is subject to the <a href="https://github.com/devlooped/stunts/blob/main/osmfeula.txt">Open Source Maintenance Fee EULA</a>:
  if you use it to generate revenue, <a href="https://github.com/sponsors/devlooped">sponsoring</a> is required.
</p>
