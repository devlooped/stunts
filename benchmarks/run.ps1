#Requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateSet('Scenarios', 'Corpus', 'All')]
    [string] $Mode = 'All',
    [string[]] $Libraries = @('Stunts', 'Stunts.DynamicProxy', 'Castle.DynamicProxy'),
    [string[]] $Scenarios = @('Stub', 'Forwarding', 'Pipeline', 'Async', 'ClassProxy', 'RefOut', 'Mixin'),
    [string[]] $TypeCounts = @('100', '1000'),
    [ValidateRange(0, [int]::MaxValue)][int] $CorpusScenarioTypes = 70,
    [ValidateRange(1, [int]::MaxValue)][int] $InstancesPerType = 4,
    [ValidateRange(1, [int]::MaxValue)][int] $MethodsPerType = 4,
    [ValidateRange(1, [int]::MaxValue)][int] $InvocationsPerMethod = 10,
    [ValidateRange(1, [int]::MaxValue)][int] $CorpusInstancesPerType = 1,
    [ValidateRange(1, [int]::MaxValue)][int] $Samples = 3,
    [ValidateRange(0, [int]::MaxValue)][int] $Warmups = 1,
    [string] $StuntsFeed,
    [switch] $EmitGeneratedFiles
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$run = Join-Path $repo "artifacts/benchmarks/$(Get-Date -Format 'yyyyMMdd-HHmmss')-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
$feed = Join-Path $run 'feed'
$packages = Join-Path $run 'packages'

$validLibraries = @('Stunts', 'Stunts.DynamicProxy', 'Castle.DynamicProxy')
$librariesList = @($Libraries | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ } | Select-Object -Unique)
foreach ($lib in $librariesList) {
    if ($lib -notin $validLibraries) { throw "Invalid library '$lib'. Allowed: $($validLibraries -join ', ')" }
}
if ($librariesList.Count -eq 0) { throw 'At least one library must be specified.' }

$validScenarios = @('Stub', 'Forwarding', 'Pipeline', 'Async', 'ClassProxy', 'RefOut', 'Mixin')
$scenariosList = @($Scenarios | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ } | Select-Object -Unique)
foreach ($sc in $scenariosList) {
    if ($sc -notin $validScenarios) { throw "Invalid scenario '$sc'. Allowed: $($validScenarios -join ', ')" }
}
if ($scenariosList.Count -eq 0) { throw 'At least one scenario must be specified.' }

$typeCountsList = @($TypeCounts | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ } | ForEach-Object {
    $parsed = 0
    if (![int]::TryParse($_, [ref]$parsed) -or $parsed -lt 1) { throw "Invalid type count '$_'. Must be a positive integer." }
    $parsed
} | Select-Object -Unique)
if ($typeCountsList.Count -eq 0) { throw 'At least one type count must be specified.' }

function Invoke-DotNet($arguments, $log, [hashtable] $envVars = $null) {
    $previous = @{}
    if ($envVars) {
        foreach ($key in $envVars.Keys) {
            $previous[$key] = [Environment]::GetEnvironmentVariable($key)
            [Environment]::SetEnvironmentVariable($key, $envVars[$key])
        }
    }
    try {
        $timer = [Diagnostics.Stopwatch]::StartNew()
        & dotnet @arguments *> $log
        $timer.Stop()
        if ($LASTEXITCODE -ne 0) {
            Get-Content $log -Tail 60 | Write-Host
            throw "dotnet $($arguments[0]) failed with exit code $LASTEXITCODE. See $log"
        }
        return $timer.Elapsed.TotalMilliseconds
    }
    finally {
        if ($envVars) {
            foreach ($key in $previous.Keys) {
                [Environment]::SetEnvironmentVariable($key, $previous[$key])
            }
        }
    }
}

function Get-RepoPackageVersions() {
    [xml]$doc = Get-Content (Join-Path $repo 'src/Directory.Packages.props')
    $map = @{}
    foreach ($node in $doc.SelectNodes('//PackageVersion')) {
        if ($node.Include -and $node.Version) {
            $map[$node.Include] = $node.Version
        }
    }
    return $map
}

function Get-NupkgVersion($nupkgPath, $packageId) {
    $zip = [IO.Compression.ZipFile]::OpenRead($nupkgPath)
    try {
        $entry = $zip.GetEntry("$packageId.nuspec")
        if (!$entry) { throw "$packageId.nuspec not found in $nupkgPath" }
        $reader = [IO.StreamReader]::new($entry.Open())
        try {
            $manifest = [xml]$reader.ReadToEnd()
            return $manifest.package.metadata.version
        }
        finally { $reader.Dispose() }
    }
    finally { $zip.Dispose() }
}

function Write-Interceptors($directory, $library) {
    if ($library -eq 'Castle.DynamicProxy') {
        @"
using System.Reflection;
using Castle.DynamicProxy;

namespace Benchmarks;

static class CastleHost
{
    public static readonly ProxyGenerator Generator = new();
    public static readonly ProxyGenerationOptions CorpusOptions = new(new CorpusObjectMethodsHook());
}

sealed class CorpusObjectMethodsHook : AllMethodsHook
{
    public override bool ShouldInterceptMethod(Type type, MethodInfo methodInfo)
        => base.ShouldInterceptMethod(type, methodInfo) ||
           (methodInfo.DeclaringType == typeof(object) && methodInfo.Name == nameof(object.ToString));
}

public interface IMixinStamp
{
    int Stamp(int input);
}

sealed class MixinStampImpl(int salt) : IMixinStamp
{
    public int Stamp(int input) => input + salt;
}

sealed class StubInterceptor : IInterceptor
{
    public static readonly StubInterceptor Instance = new();
    public void Intercept(IInvocation invocation)
        => invocation.ReturnValue = (int)invocation.Arguments[0]! + 1;
}

sealed class PassThroughInterceptor : IInterceptor
{
    public static readonly PassThroughInterceptor Instance = new();
    public void Intercept(IInvocation invocation) => invocation.Proceed();
}

sealed class GuardCountInterceptor : IInterceptor
{
    public int Count;
    public void Intercept(IInvocation invocation)
    {
        if ((int)invocation.Arguments[0]! < 0)
            throw new ArgumentOutOfRangeException("key");
        Count++;
        invocation.Proceed();
    }
}

sealed class AddTenInterceptor : IInterceptor
{
    public static readonly AddTenInterceptor Instance = new();
    public void Intercept(IInvocation invocation)
    {
        invocation.Proceed();
        invocation.ReturnValue = (int)invocation.ReturnValue! + 10;
    }
}

sealed class AsyncTransformInterceptor : IInterceptor
{
    public static readonly AsyncTransformInterceptor Instance = new();
    public void Intercept(IInvocation invocation)
    {
        invocation.Proceed();
        if (invocation.ReturnValue is Task<int> task)
        {
            invocation.ReturnValue = task.IsCompletedSuccessfully
                ? Task.FromResult(task.Result + 1)
                : TransformTask(task);
        }
        else if (invocation.ReturnValue is ValueTask<int> valueTask)
        {
            invocation.ReturnValue = valueTask.IsCompletedSuccessfully
                ? new ValueTask<int>(valueTask.Result + 1)
                : TransformValueTask(valueTask);
        }
    }

    static async Task<int> TransformTask(Task<int> task) => await task.ConfigureAwait(false) + 1;
    static async ValueTask<int> TransformValueTask(ValueTask<int> task) => await task.ConfigureAwait(false) + 1;
}

sealed class VirtualIncrementInterceptor : IInterceptor
{
    public int Count;
    public void Intercept(IInvocation invocation)
    {
        Count++;
        invocation.Proceed();
        invocation.ReturnValue = (int)invocation.ReturnValue! + 1;
    }
}

sealed class RefOutIncrementInterceptor : IInterceptor
{
    public static readonly RefOutIncrementInterceptor Instance = new();
    public void Intercept(IInvocation invocation)
    {
        invocation.Proceed();
        invocation.Arguments[1] = (int)invocation.Arguments[1]! + 1;
        invocation.Arguments[2] = (int)invocation.Arguments[2]! + 1;
    }
}

sealed class CorpusInterceptor : IInterceptor
{
    public static readonly CorpusInterceptor Instance = new();
    public void Intercept(IInvocation invocation)
        => invocation.ReturnValue = invocation.Method.Name;
}

static class CastleCorpus
{
    public static T Create<T>()
    {
        var type = typeof(T);
        return type.IsInterface
            ? (T)CastleHost.Generator.CreateClassProxy(typeof(object), [type], CastleHost.CorpusOptions, CorpusInterceptor.Instance)
            : (T)CastleHost.Generator.CreateClassProxy(type, CorpusInterceptor.Instance);
    }
}

static class CorpusHelper
{
    public static object Attach(object proxy) => proxy;
}
"@ | Set-Content (Join-Path $directory 'Interceptors.cs') -Encoding utf8
    }
    else {
        @"
using Stunts;

namespace Benchmarks;

public interface IMixinStamp
{
    int Stamp(int input);
}

sealed class MixinStampImpl(int salt) : IMixinStamp
{
    public int Stamp(int input) => input + salt;
}

sealed class StubBehavior : IStuntBehavior
{
    public static readonly StubBehavior Instance = new();
    public bool AppliesTo(IMethodInvocation invocation) => true;
    public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
        => invocation.CreateValueReturn(invocation.Arguments.Get<int>(0) + 1);
}

sealed class GuardCountBehavior : IStuntBehavior
{
    public int Count;
    public bool AppliesTo(IMethodInvocation invocation) => true;
    public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
    {
        if (invocation.Arguments.Get<int>(0) < 0)
            throw new ArgumentOutOfRangeException("key");
        Count++;
        return next(invocation);
    }
}

sealed class AddTenBehavior : IStuntBehavior
{
    public static readonly AddTenBehavior Instance = new();
    public bool AppliesTo(IMethodInvocation invocation) => true;
    public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
    {
        var result = next(invocation);
        return result.Exception == null
            ? result.WithReturnValue((int)result.ReturnValue! + 10)
            : result;
    }
}

sealed class AsyncTransformBehavior : IStuntBehavior
{
    public static readonly AsyncTransformBehavior Instance = new();
    static readonly ProceedHandler Callback = static (outcome, _) => ValueTask.FromResult(
        outcome.Exception == null && !outcome.IsCanceled
            ? ProceedOutcome.FromValue((int)outcome.Value! + 1)
            : outcome);

    public bool AppliesTo(IMethodInvocation invocation) => true;
    public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
        => invocation.Proceed(next, Callback);
}

sealed class VirtualIncrementBehavior : IStuntBehavior
{
    public int Count;
    public bool AppliesTo(IMethodInvocation invocation) => true;
    public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
    {
        Count++;
        var result = next(invocation);
        return result.Exception == null
            ? result.WithReturnValue((int)result.ReturnValue! + 1)
            : result;
    }
}

sealed class RefOutIncrementBehavior : IStuntBehavior
{
    public static readonly RefOutIncrementBehavior Instance = new();
    public bool AppliesTo(IMethodInvocation invocation) => true;
    public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
    {
        var result = next(invocation);
        if (result.Exception != null)
            return result;
        var state = result.Outputs.Get<int>(0) + 1;
        var value = result.Outputs.Get<int>(1) + 1;
        return invocation.CreateValueReturn(result.ReturnValue, state, value);
    }
}

sealed class CorpusBehavior : IStuntBehavior
{
    public static readonly CorpusBehavior Instance = new();
    public bool AppliesTo(IMethodInvocation invocation) => true;
    public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
        => invocation.CreateValueReturn(invocation.MethodBase.Name);
}

static class CorpusHelper
{
    public static object Attach(object proxy)
    {
        ((IStunt)proxy).Behaviors.Add(CorpusBehavior.Instance);
        return proxy;
    }
}
"@ | Set-Content (Join-Path $directory 'Interceptors.cs') -Encoding utf8
    }
}

function Append-ScenarioWorkload([Text.StringBuilder] $sb, [int] $index, [string] $scenario, [string] $library) {
    $isCastle = $library -eq 'Castle.DynamicProxy'

    switch ($scenario) {
        'Stub' {
            $contract = "IStubService$index"
            $methods = [Collections.Generic.List[string]]::new($MethodsPerType)
            $calls = [Collections.Generic.List[string]]::new($MethodsPerType)
            for ($m = 1; $m -le $MethodsPerType; $m++) {
                $name = "Compute${index}_$m"
                $methods.Add("    int $name(int key);")
                $calls.Add("                Check(proxy.$name($m), $($m + 1));")
            }
            $createLine = if ($isCastle) {
                "            proxies[i] = CastleHost.Generator.CreateInterfaceProxyWithoutTarget<$contract>(StubInterceptor.Instance);"
            } else {
                "            var proxy = Stunt.Of<$contract>();`n            ((IStunt)proxy).Behaviors.Add(StubBehavior.Instance);`n            proxies[i] = proxy;"
            }
            [void]$sb.AppendLine(@"
public interface $contract
{
$($methods -join "`n")
}

sealed class Workload$index(int instances, int invocations) : Workload("Stub")
{
    readonly $contract[] proxies = new $contract[instances];
    public override int ItemCount => instances;

    public override void Create()
    {
        for (var i = 0; i < proxies.Length; i++)
        {
$createLine
        }
    }

    public override void Invoke()
    {
        for (var round = 0; round < invocations; round++)
        {
            foreach (var proxy in proxies)
            {
$($calls -join "`n")
            }
        }
    }

    static void Check(int actual, int expected)
    {
        if (actual != expected)
            throw new InvalidOperationException(`$"Expected {expected}, received {actual}.");
    }
}
"@)
        }

        'Forwarding' {
            $contract = "IForwardService$index"
            $impl = "ForwardServiceImpl$index"
            $methods = [Collections.Generic.List[string]]::new($MethodsPerType)
            $implMethods = [Collections.Generic.List[string]]::new($MethodsPerType)
            $calls = [Collections.Generic.List[string]]::new($MethodsPerType)
            for ($m = 1; $m -le $MethodsPerType; $m++) {
                $name = "Forward${index}_$m"
                $methods.Add("    int $name(int key);")
                $implMethods.Add("    public int $name(int key) => key + $m;")
                $calls.Add("                Check(proxy.$name($m), $($m + $m));")
            }
            $createLine = if ($isCastle) {
                "            proxies[i] = CastleHost.Generator.CreateInterfaceProxyWithTarget<$contract>(targets[i], PassThroughInterceptor.Instance);"
            } else {
                "            var proxy = Stunt.Of<$contract>();`n            ((IStunt)proxy).Behaviors.Add(new TargetBehavior(targets[i]));`n            proxies[i] = proxy;"
            }
            [void]$sb.AppendLine(@"
public interface $contract
{
$($methods -join "`n")
}

sealed class $impl : $contract
{
$($implMethods -join "`n")
}

sealed class Workload$index : Workload
{
    readonly int invocations;
    readonly $contract[] targets;
    readonly $contract[] proxies;
    public override int ItemCount => proxies.Length;

    public Workload$index(int instances, int invocations) : base("Forwarding")
    {
        this.invocations = invocations;
        targets = new $contract[instances];
        proxies = new $contract[instances];
        for (var i = 0; i < instances; i++)
            targets[i] = new $impl();
    }

    public override void Create()
    {
        for (var i = 0; i < proxies.Length; i++)
        {
$createLine
        }
    }

    public override void Invoke()
    {
        for (var round = 0; round < invocations; round++)
        {
            foreach (var proxy in proxies)
            {
$($calls -join "`n")
            }
        }
    }

    static void Check(int actual, int expected)
    {
        if (actual != expected)
            throw new InvalidOperationException(`$"Expected {expected}, received {actual}.");
    }
}
"@)
        }

        'Pipeline' {
            $contract = "IPipelineService$index"
            $impl = "PipelineServiceImpl$index"
            $counterType = if ($isCastle) { 'GuardCountInterceptor' } else { 'GuardCountBehavior' }
            $methods = [Collections.Generic.List[string]]::new($MethodsPerType)
            $implMethods = [Collections.Generic.List[string]]::new($MethodsPerType)
            $calls = [Collections.Generic.List[string]]::new($MethodsPerType)
            for ($m = 1; $m -le $MethodsPerType; $m++) {
                $name = "Pipe${index}_$m"
                $methods.Add("    int $name(int key);")
                $implMethods.Add("    public int $name(int key) => key + $m;")
                $calls.Add("                Check(proxy.$name($m), $($m + $m + 10));")
            }
            $createLine = if ($isCastle) {
                "            var counter = new $counterType();`n            counters[i] = counter;`n            proxies[i] = CastleHost.Generator.CreateInterfaceProxyWithTarget<$contract>(targets[i], counter, AddTenInterceptor.Instance);"
            } else {
                "            var counter = new $counterType();`n            counters[i] = counter;`n            var proxy = Stunt.Of<$contract>();`n            var behaviors = ((IStunt)proxy).Behaviors;`n            behaviors.Add(counter);`n            behaviors.Add(AddTenBehavior.Instance);`n            behaviors.Add(new TargetBehavior(targets[i]));`n            proxies[i] = proxy;"
            }
            [void]$sb.AppendLine(@"
public interface $contract
{
$($methods -join "`n")
}

sealed class $impl : $contract
{
$($implMethods -join "`n")
}

sealed class Workload$index : Workload
{
    readonly int invocations;
    readonly $contract[] targets;
    readonly $contract[] proxies;
    readonly $counterType[] counters;
    public override int ItemCount => proxies.Length;

    public Workload$index(int instances, int invocations) : base("Pipeline")
    {
        this.invocations = invocations;
        targets = new $contract[instances];
        proxies = new $contract[instances];
        counters = new $counterType[instances];
        for (var i = 0; i < instances; i++)
            targets[i] = new $impl();
    }

    public override void Create()
    {
        for (var i = 0; i < proxies.Length; i++)
        {
$createLine
        }
    }

    public override void Invoke()
    {
        for (var round = 0; round < invocations; round++)
        {
            foreach (var proxy in proxies)
            {
$($calls -join "`n")
            }
        }
        var expected = invocations * $MethodsPerType;
        foreach (var counter in counters)
            Check(counter.Count, expected);
    }

    static void Check(int actual, int expected)
    {
        if (actual != expected)
            throw new InvalidOperationException(`$"Expected {expected}, received {actual}.");
    }
}
"@)
        }

        'Async' {
            $contract = "IAsyncService$index"
            $impl = "AsyncServiceImpl$index"
            $methods = [Collections.Generic.List[string]]::new($MethodsPerType)
            $implMethods = [Collections.Generic.List[string]]::new($MethodsPerType)
            $calls = [Collections.Generic.List[string]]::new($MethodsPerType)
            for ($m = 1; $m -le $MethodsPerType; $m++) {
                if ($m % 2 -eq 1) {
                    $name = "ReadTask${index}_$m"
                    $methods.Add("    Task<int> $name(int key);")
                    $implMethods.Add("    public Task<int> $name(int key) => Task.FromResult(key + $m);")
                } else {
                    $name = "ReadValueTask${index}_$m"
                    $methods.Add("    ValueTask<int> $name(int key);")
                    $implMethods.Add("    public ValueTask<int> $name(int key) => new(key + $m);")
                }
                $calls.Add("                Check(await proxy.$name($m).ConfigureAwait(false), $($m + $m + 1));")
            }
            $createLine = if ($isCastle) {
                "            proxies[i] = CastleHost.Generator.CreateInterfaceProxyWithTarget<$contract>(targets[i], AsyncTransformInterceptor.Instance);"
            } else {
                "            var proxy = Stunt.Of<$contract>();`n            var behaviors = ((IStunt)proxy).Behaviors;`n            behaviors.Add(AsyncTransformBehavior.Instance);`n            behaviors.Add(new TargetBehavior(targets[i]));`n            proxies[i] = proxy;"
            }
            [void]$sb.AppendLine(@"
public interface $contract
{
$($methods -join "`n")
}

sealed class $impl : $contract
{
$($implMethods -join "`n")
}

sealed class Workload$index : Workload
{
    readonly int invocations;
    readonly $contract[] targets;
    readonly $contract[] proxies;
    public override int ItemCount => proxies.Length;

    public Workload$index(int instances, int invocations) : base("Async")
    {
        this.invocations = invocations;
        targets = new $contract[instances];
        proxies = new $contract[instances];
        for (var i = 0; i < instances; i++)
            targets[i] = new $impl();
    }

    public override void Create()
    {
        for (var i = 0; i < proxies.Length; i++)
        {
$createLine
        }
    }

    public override async ValueTask InvokeAsync()
    {
        for (var round = 0; round < invocations; round++)
        {
            foreach (var proxy in proxies)
            {
$($calls -join "`n")
            }
        }
    }

    static void Check(int actual, int expected)
    {
        if (actual != expected)
            throw new InvalidOperationException(`$"Expected {expected}, received {actual}.");
    }
}
"@)
        }

        'ClassProxy' {
            $baseClass = "ClassServiceBase$index"
            $interceptorType = if ($isCastle) { 'VirtualIncrementInterceptor' } else { 'VirtualIncrementBehavior' }
            $methods = [Collections.Generic.List[string]]::new($MethodsPerType)
            $calls = [Collections.Generic.List[string]]::new($MethodsPerType)
            for ($m = 1; $m -le $MethodsPerType; $m++) {
                $name = "Virtual${index}_$m"
                $methods.Add("    public virtual int $name(int key) => key + $m;")
                $calls.Add("                Check(proxy.$name($m), $($m + $m + 1));")
            }
            $createLine = if ($isCastle) {
                "            var interceptor = new $interceptorType();`n            interceptors[i] = interceptor;`n            proxies[i] = CastleHost.Generator.CreateClassProxy<$baseClass>(interceptor);"
            } else {
                "            var interceptor = new $interceptorType();`n            interceptors[i] = interceptor;`n            var proxy = Stunt.Of<$baseClass>();`n            ((IStunt)proxy).Behaviors.Add(interceptor);`n            proxies[i] = proxy;"
            }
            [void]$sb.AppendLine(@"
public class $baseClass
{
$($methods -join "`n")
}

sealed class Workload$index(int instances, int invocations) : Workload("ClassProxy")
{
    readonly $baseClass[] proxies = new $baseClass[instances];
    readonly $interceptorType[] interceptors = new $interceptorType[instances];
    public override int ItemCount => instances;

    public override void Create()
    {
        for (var i = 0; i < proxies.Length; i++)
        {
$createLine
        }
    }

    public override void Invoke()
    {
        for (var round = 0; round < invocations; round++)
        {
            foreach (var proxy in proxies)
            {
$($calls -join "`n")
            }
        }
        var expected = invocations * $MethodsPerType;
        foreach (var interceptor in interceptors)
            Check(interceptor.Count, expected);
    }

    static void Check(int actual, int expected)
    {
        if (actual != expected)
            throw new InvalidOperationException(`$"Expected {expected}, received {actual}.");
    }
}
"@)
        }

        'RefOut' {
            $contract = "IRefOutService$index"
            $impl = "RefOutServiceImpl$index"
            $methods = [Collections.Generic.List[string]]::new($MethodsPerType)
            $implMethods = [Collections.Generic.List[string]]::new($MethodsPerType)
            $calls = [Collections.Generic.List[string]]::new($MethodsPerType)
            for ($m = 1; $m -le $MethodsPerType; $m++) {
                $name = "TryTransform${index}_$m"
                $methods.Add("    bool $name(int key, ref int state, out int result);")
                $implMethods.Add("    public bool $name(int key, ref int state, out int result) { state += key; result = state + $m; return true; }")
                $calls.Add("                { var state = 10; var ok = proxy.$name($m, ref state, out var result); Check(ok, state, result, $(10 + $m + 1), $(10 + $m + $m + 1)); }")
            }
            $createLine = if ($isCastle) {
                "            proxies[i] = CastleHost.Generator.CreateInterfaceProxyWithTarget<$contract>(targets[i], RefOutIncrementInterceptor.Instance);"
            } else {
                "            var proxy = Stunt.Of<$contract>();`n            var behaviors = ((IStunt)proxy).Behaviors;`n            behaviors.Add(RefOutIncrementBehavior.Instance);`n            behaviors.Add(new TargetBehavior(targets[i]));`n            proxies[i] = proxy;"
            }
            [void]$sb.AppendLine(@"
public interface $contract
{
$($methods -join "`n")
}

sealed class $impl : $contract
{
$($implMethods -join "`n")
}

sealed class Workload$index : Workload
{
    readonly int invocations;
    readonly $contract[] targets;
    readonly $contract[] proxies;
    public override int ItemCount => proxies.Length;

    public Workload$index(int instances, int invocations) : base("RefOut")
    {
        this.invocations = invocations;
        targets = new $contract[instances];
        proxies = new $contract[instances];
        for (var i = 0; i < instances; i++)
            targets[i] = new $impl();
    }

    public override void Create()
    {
        for (var i = 0; i < proxies.Length; i++)
        {
$createLine
        }
    }

    public override void Invoke()
    {
        for (var round = 0; round < invocations; round++)
        {
            foreach (var proxy in proxies)
            {
$($calls -join "`n")
            }
        }
    }

    static void Check(bool ok, int state, int result, int expectedState, int expectedResult)
    {
        if (!ok || state != expectedState || result != expectedResult)
            throw new InvalidOperationException(`$"Expected ({expectedState}, {expectedResult}), received ({ok}, {state}, {result}).");
    }
}
"@)
        }

        'Mixin' {
            $contract = "IMixinService$index"
            $impl = "MixinServiceImpl$index"
            $half = [math]::Max(1, [int][math]::Floor($MethodsPerType / 2))
            $methods = [Collections.Generic.List[string]]::new($half)
            $implMethods = [Collections.Generic.List[string]]::new($half)
            $calls = [Collections.Generic.List[string]]::new($MethodsPerType)
            for ($m = 1; $m -le $half; $m++) {
                $name = "Work${index}_$m"
                $methods.Add("    int $name(int key);")
                $implMethods.Add("    public int $name(int key) => key + $m;")
                $calls.Add("                Check(proxy.$name($m), $($m + $m));")
            }
            for ($m = $half + 1; $m -le $MethodsPerType; $m++) {
                $calls.Add("                Check(mixin.Stamp($m), $($m + 100));")
            }
            $createLine = if ($isCastle) {
                "            var options = new ProxyGenerationOptions();`n            options.AddMixinInstance(mixins[i]);`n            proxies[i] = CastleHost.Generator.CreateInterfaceProxyWithTarget<$contract>(targets[i], options, PassThroughInterceptor.Instance);"
            } else {
                "            var proxy = Stunt.Of<$contract, IMixinStamp>();`n            var behaviors = ((IStunt)proxy).Behaviors;`n            behaviors.Add(new MixinBehavior<IMixinStamp>(mixins[i]));`n            behaviors.Add(new TargetBehavior(targets[i]));`n            proxies[i] = proxy;"
            }
            [void]$sb.AppendLine(@"
public interface $contract
{
$($methods -join "`n")
}

sealed class $impl : $contract
{
$($implMethods -join "`n")
}

sealed class Workload$index : Workload
{
    readonly int invocations;
    readonly $contract[] targets;
    readonly IMixinStamp[] mixins;
    readonly $contract[] proxies;
    public override int ItemCount => proxies.Length;

    public Workload$index(int instances, int invocations) : base("Mixin")
    {
        this.invocations = invocations;
        targets = new $contract[instances];
        mixins = new IMixinStamp[instances];
        proxies = new $contract[instances];
        for (var i = 0; i < instances; i++)
        {
            targets[i] = new $impl();
            mixins[i] = new MixinStampImpl(100);
        }
    }

    public override void Create()
    {
        for (var i = 0; i < proxies.Length; i++)
        {
$createLine
        }
    }

    public override void Invoke()
    {
        for (var round = 0; round < invocations; round++)
        {
            foreach (var proxy in proxies)
            {
                var mixin = (IMixinStamp)proxy;
$($calls -join "`n")
            }
        }
    }

    static void Check(int actual, int expected)
    {
        if (actual != expected)
            throw new InvalidOperationException(`$"Expected {expected}, received {actual}.");
    }
}
"@)
        }
    }
}

function Write-ScenarioWorkloads($directory, $typeCount, $library, [bool] $includeCorpusWorkload = $false) {
    $header = if ($library -eq 'Castle.DynamicProxy') {
        "using Castle.DynamicProxy;`n`nnamespace Benchmarks;`n"
    } else {
        "using Stunts;`n`nnamespace Benchmarks;`n"
    }

    $batchSize = 50
    $fileIndex = 0
    $sb = [Text.StringBuilder]::new(65536)
    [void]$sb.AppendLine($header)

    for ($index = 1; $index -le $typeCount; $index++) {
        $scenario = $scenariosList[($index - 1) % $scenariosList.Count]
        Append-ScenarioWorkload $sb $index $scenario $library

        if (($index % $batchSize) -eq 0 -or $index -eq $typeCount) {
            $sb.ToString() | Set-Content (Join-Path $directory "Workloads_$fileIndex.cs") -Encoding utf8
            $fileIndex++
            if ($index -lt $typeCount) {
                $sb = [Text.StringBuilder]::new(65536)
                [void]$sb.AppendLine($header)
            }
        }
    }

    $factories = [Collections.Generic.List[string]]::new($typeCount + 1)
    if ($includeCorpusWorkload) {
        $factories.Add('        new CorpusInterfacesWorkload(corpusInstances),')
    }
    for ($index = 1; $index -le $typeCount; $index++) {
        $factories.Add("        new Workload$index(instances, invocations),")
    }

    @"
using Benchmarks;

static class Workloads
{
    public static Workload[] Create(int instances, int invocations, int corpusInstances) =>
    [
$($factories -join "`n")
    ];
}
"@ | Set-Content (Join-Path $directory 'Workloads.cs') -Encoding utf8
}

function Write-CorpusFiles($directory, $library) {
    $sourcePath = Join-Path $repo 'src/Acceptance/Compiled/Stunts.cs'
    $raw = [IO.File]::ReadAllText($sourcePath)

    $pattern = [regex]'(?m)^    static void (Create(\d+))\(\)\r?\n        => _ = global::Stunts\.Stunt\.Of<([^\r\n]+)>\(\);'
    $nonGenericEntries = [Collections.Generic.List[object]]::new(7000)

    $callTarget = if ($library -eq 'Castle.DynamicProxy') {
        'global::Benchmarks.CastleCorpus.Create'
    } else {
        'global::Stunts.Stunt.Of'
    }

    $transformed = $pattern.Replace($raw, {
        param($match)
        $methodName = $match.Groups[1].Value
        $typeExpr = $match.Groups[3].Value
        $nonGenericEntries.Add([pscustomobject]@{
            Method = $methodName
            Type = $typeExpr
        })
        return "    internal static object $methodName() => $callTarget<$typeExpr>();"
    })

    if ($library -eq 'Castle.DynamicProxy') {
        $transformed = $transformed.Replace('global::Stunts.Stunt.Of<', 'global::Benchmarks.CastleCorpus.Create<')
    }

    $transformed = $transformed.Replace('static class GeneratedStunts', 'internal static class GeneratedStunts')
    [IO.File]::WriteAllText((Join-Path $directory 'CorpusStunts.cs'), $transformed, [Text.UTF8Encoding]::new($false))

    # Build chunked catalog registration for all closed corpus types so runtime can
    # filter proxyable real-world interfaces via pure reflection metadata (no proxy
    # creation during filtering) and benchmark creating + intercepting them.
    $chunkSize = 256
    $chunks = [int][math]::Ceiling($nonGenericEntries.Count / $chunkSize)
    $sb = [Text.StringBuilder]::new(512 * 1024)
    [void]$sb.AppendLine(@"
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Benchmarks;

static class CorpusCatalog
{
    public static (Type Type, Func<object> Create)[] GetEntries()
    {
        var list = new List<(Type, Func<object>)>($($nonGenericEntries.Count));
"@)
    for ($c = 0; $c -lt $chunks; $c++) {
        [void]$sb.AppendLine("        AddChunk$c(list);")
    }
    [void]$sb.AppendLine(@"
        return list.ToArray();
    }
"@)

    for ($c = 0; $c -lt $chunks; $c++) {
        $start = $c * $chunkSize
        $end = [math]::Min($start + $chunkSize, $nonGenericEntries.Count)
        [void]$sb.AppendLine("    [MethodImpl(MethodImplOptions.NoInlining)]")
        [void]$sb.AppendLine("    static void AddChunk$c(List<(Type, Func<object>)> list)")
        [void]$sb.AppendLine("    {")
        for ($i = $start; $i -lt $end; $i++) {
            $entry = $nonGenericEntries[$i]
            [void]$sb.AppendLine("        list.Add((typeof($($entry.Type)), static () => global::ComparisonPackages.GeneratedStunts.$($entry.Method)()));")
        }
        [void]$sb.AppendLine("    }")
    }

    [void]$sb.AppendLine(@"
}

sealed class CorpusInterfacesWorkload : Workload
{
    static readonly Func<object>[] Factories = SelectBenchmarkableInterfaces();
    readonly int instances;
    readonly object?[] proxies;
    int succeeded;

    public override int ItemCount => succeeded > 0 ? succeeded : Factories.Length * instances;

    public CorpusInterfacesWorkload(int instances) : base("CorpusInterfaces")
    {
        this.instances = instances;
        proxies = new object?[Factories.Length * instances];
    }

    public override void Create()
    {
        var count = 0;
        var slot = 0;
        for (var round = 0; round < instances; round++)
        {
            for (var i = 0; i < Factories.Length; i++)
            {
                var proxy = CorpusHelper.Attach(Factories[i]());
                proxies[slot++] = proxy;
                count++;
            }
        }
        succeeded = count;
    }

    public override void Invoke()
    {
        for (var i = 0; i < proxies.Length; i++)
        {
            var proxy = proxies[i];
            if (proxy != null)
            {
                var text = proxy.ToString();
                if (!string.Equals(text, nameof(object.ToString), StringComparison.Ordinal))
                    throw new InvalidOperationException(`$"Expected ToString, received {text ?? "<null>"}.");
            }
        }
    }

    // Pure metadata filter (never creates proxies) selecting real-world interfaces
    // that both Stunts and Castle.DynamicProxy support cleanly without Reflection.Emit
    // limitations (pointers, ref structs, by-ref returns, static abstract members).
    static Func<object>[] SelectBenchmarkableInterfaces()
    {
        var entries = CorpusCatalog.GetEntries();
        var selected = new List<Func<object>>(entries.Length);
        foreach (var (type, create) in entries)
        {
            if (IsBenchmarkableInterface(type))
                selected.Add(create);
        }
        return selected.ToArray();
    }

    static bool IsBenchmarkableInterface(Type type)
    {
        if (!type.IsInterface || type.ContainsGenericParameters)
            return false;

        foreach (var iface in type.GetInterfaces().Append(type))
        {
            foreach (var method in iface.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            {
                if (method.IsStatic)
                    continue;
                if (HasUnsupportedSignature(method.ReturnType))
                    return false;
                if (method.ReturnType.IsByRef)
                    return false;
                foreach (var param in method.GetParameters())
                {
                    if (HasUnsupportedSignature(param.ParameterType))
                        return false;
                }
            }
        }
        return true;
    }

    static bool HasUnsupportedSignature(Type type)
    {
        if (type.IsPointer || type.IsFunctionPointer || type.IsByRefLike)
            return true;
        if (type.HasElementType && HasUnsupportedSignature(type.GetElementType()!))
            return true;
        if (type.IsGenericType)
        {
            foreach (var arg in type.GetGenericArguments())
            {
                if (HasUnsupportedSignature(arg))
                    return true;
            }
        }
        return false;
    }
}
"@)

    [IO.File]::WriteAllText((Join-Path $directory 'CorpusWorkload.cs'), $sb.ToString(), [Text.UTF8Encoding]::new($false))
    return $nonGenericEntries.Count
}

function Add-Result($scaleName, $library, $version, $typeCount, $sample, $scenario, $metric, $wallMs, $compilerMs, $generatorMs, $assemblyBytes, $allocatedBytes, $items) {
    [pscustomobject]@{
        Scale = $scaleName
        Library = $library
        Version = $version
        Types = $typeCount
        Sample = $sample
        Scenario = $scenario
        Metric = $metric
        WallMs = if ($null -ne $wallMs) { [math]::Round([double]$wallMs, 3) }
        CompilerMs = $compilerMs
        GeneratorMs = if ($null -ne $generatorMs) { [math]::Round([double]$generatorMs, 3) }
        AssemblyBytes = $assemblyBytes
        AllocatedBytes = $allocatedBytes
        Items = $items
    } | Export-Csv (Join-Path $run 'samples.csv') -Append -NoTypeInformation
}

function Get-Median($values) {
    $filtered = @($values | Where-Object { $_ -ne '' -and $null -ne $_ } | ForEach-Object { [double]$_ } | Sort-Object)
    if ($filtered.Count -eq 0) { return $null }
    $mid = [int][math]::Floor($filtered.Count / 2)
    if ($filtered.Count % 2 -eq 1) { return [math]::Round($filtered[$mid], 3) }
    return [math]::Round(($filtered[$mid - 1] + $filtered[$mid]) / 2, 3)
}

function Get-Comparison($summary) {
    foreach ($scale in ($summary | Group-Object Scale)) {
        $byLib = @{}
        foreach ($libGroup in ($scale.Group | Group-Object Library)) {
            $map = @{}
            foreach ($row in $libGroup.Group) {
                $map["$($row.Scenario)|$($row.Metric)"] = $row
            }
            $byLib[$libGroup.Name] = $map
        }

        if (!$byLib.ContainsKey('Stunts') -or !$byLib.ContainsKey('Castle.DynamicProxy')) {
            continue
        }

        $stuntsMap = $byLib['Stunts']
        $castleMap = $byLib['Castle.DynamicProxy']
        $dynMap = if ($byLib.ContainsKey('Stunts.DynamicProxy')) { $byLib['Stunts.DynamicProxy'] } else { $null }

        $orderedKeys = $scale.Group | Where-Object Library -eq 'Stunts' | ForEach-Object { "$($_.Scenario)|$($_.Metric)" }
        foreach ($key in $orderedKeys) {
            $sRow = $stuntsMap[$key]
            $cRow = $castleMap[$key]
            if (!$sRow -or !$cRow) { continue }
            $dRow = if ($dynMap) { $dynMap[$key] } else { $null }

            $fields = switch -Wildcard ($sRow.Metric) {
                '*rebuild' { @('MedianWallMs', 'MedianCompilerMs', 'AssemblyBytes') }
                'Startup' { @('MedianWallMs', 'MedianAllocatedBytes') }
                'Process wall' { @('MedianWallMs') }
                default { @('MedianWallMs', 'MedianAllocatedBytes') }
            }

            foreach ($field in $fields) {
                $sVal = $sRow.$field
                $cVal = $cRow.$field
                if ($null -eq $sVal -or $sVal -eq '' -or $null -eq $cVal -or $cVal -eq '') { continue }
                $sNum = [double]$sVal
                $cNum = [double]$cVal
                $dNum = if ($dRow -and $dRow.$field -ne '' -and $null -ne $dRow.$field) { [double]$dRow.$field } else { $null }

                [pscustomobject]@{
                    Scale = $scale.Name
                    Scenario = $sRow.Scenario
                    Metric = "$($sRow.Metric) ($field)"
                    Stunts = $sNum
                    StuntsDynamic = $dNum
                    Castle = $cNum
                    StuntsVsCastle = if ($cNum -gt 0) { [math]::Round($sNum / $cNum, 4) }
                    CastleOverStunts = if ($sNum -gt 0) { [math]::Round($cNum / $sNum, 2) }
                }
            }
        }
    }
}

New-Item -ItemType Directory -Path $feed -Force | Out-Null
Write-Host "Benchmark artifacts: $run"

$repoPackages = Get-RepoPackageVersions
$castleVersion = $repoPackages['Castle.Core']
if (!$castleVersion) { $castleVersion = '5.2.1' }
$asyncInterfacesVersion = $repoPackages['Microsoft.Bcl.AsyncInterfaces']
if (!$asyncInterfacesVersion) { $asyncInterfacesVersion = '10.0.12' }
$moqVersion = $repoPackages['Moq']
if (!$moqVersion) { $moqVersion = '4.21.0' }

$needsStunts = $librariesList -contains 'Stunts' -or $librariesList -contains 'Stunts.DynamicProxy'
$needsDynamic = $librariesList -contains 'Stunts.DynamicProxy'

if ($needsStunts) {
    if ($StuntsFeed) {
        $resolvedFeed = Resolve-Path $StuntsFeed
        Copy-Item -Path (Join-Path $resolvedFeed 'Stunts.*.nupkg') -Destination $feed -Force
    } else {
        Write-Host 'Packing Stunts from this checkout'
        $null = Invoke-DotNet @('pack', (Join-Path $repo 'src/Stunts.Package/Stunts.Package.msbuildproj'),
            '-c', 'Release', '-o', $feed, "-p:PackageOutputPath=$feed",
            "-p:RestorePackagesPath=$run/build-packages", '-p:UseSharedCompilation=false') (Join-Path $run 'pack-stunts.log')
        if ($needsDynamic) {
            Write-Host 'Packing Stunts.DynamicProxy from this checkout'
            $null = Invoke-DotNet @('pack', (Join-Path $repo 'src/Stunts.DynamicProxy/Stunts.DynamicProxy.csproj'),
                '-c', 'Release', '-o', $feed, "-p:PackageOutputPath=$feed",
                "-p:RestorePackagesPath=$run/build-packages", '-p:UseSharedCompilation=false') (Join-Path $run 'pack-dynamic.log')
        }
    }
}

$stuntsPackage = Get-ChildItem $feed -Filter 'Stunts.*.nupkg' |
    Where-Object { $_.Name -notlike 'Stunts.CompiledProxy.*' -and $_.Name -notlike 'Stunts.DynamicProxy.*' -and $_.Name -notlike 'Stunts.Extensions.*' -and $_.Name -notlike 'Stunts.DependencyInjection.*' } |
    Select-Object -First 1
$dynamicPackage = Get-ChildItem $feed -Filter 'Stunts.DynamicProxy.*.nupkg' | Select-Object -First 1

if ($needsStunts -and !$stuntsPackage) { throw "Stunts package not found in $feed" }
if ($needsDynamic -and !$dynamicPackage) { throw "Stunts.DynamicProxy package not found in $feed" }

$stuntsVersion = if ($stuntsPackage) { Get-NupkgVersion $stuntsPackage.FullName 'Stunts' } else { '' }
$dynamicVersion = if ($dynamicPackage) { Get-NupkgVersion $dynamicPackage.FullName 'Stunts.DynamicProxy' } else { '' }

$versions = [ordered]@{
    'Stunts' = $stuntsVersion
    'Stunts.DynamicProxy' = $dynamicVersion
    'Castle.DynamicProxy' = $castleVersion
}

$config = Join-Path $run 'nuget.config'
@"
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <clear />
    <packageSource key="local">
      <package pattern="Stunts" />
      <package pattern="Stunts.*" />
    </packageSource>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content $config -Encoding utf8

$null = Invoke-DotNet @('--info') (Join-Path $run 'dotnet-info.log')
[ordered]@{
    Mode = $Mode
    Libraries = $librariesList
    Scenarios = $scenariosList
    Versions = $versions
    HarnessDispatch = 'Virtual'
    StuntsSha256 = if ($stuntsPackage) { (Get-FileHash -LiteralPath $stuntsPackage.FullName).Hash }
    StuntsDynamicProxySha256 = if ($dynamicPackage) { (Get-FileHash -LiteralPath $dynamicPackage.FullName).Hash }
    TypeCounts = $typeCountsList
    CorpusScenarioTypes = $CorpusScenarioTypes
    InstancesPerType = $InstancesPerType
    MethodsPerType = $MethodsPerType
    InvocationsPerMethod = $InvocationsPerMethod
    CorpusInstancesPerType = $CorpusInstancesPerType
    Samples = $Samples
    Warmups = $Warmups
    EmitGeneratedFiles = [bool]$EmitGeneratedFiles
    ProcessorCount = [Environment]::ProcessorCount
} | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $run 'config.json') -Encoding utf8

# Assemble benchmark scales to execute.
$scales = [Collections.Generic.List[object]]::new()
if ($Mode -in 'Scenarios', 'All') {
    foreach ($typeCount in $typeCountsList) {
        $scales.Add([pscustomobject]@{
            Name = "$typeCount-types"
            IsCorpus = $false
            TypeCount = $typeCount
        })
    }
}
if ($Mode -in 'Corpus', 'All') {
    $scales.Add([pscustomobject]@{
        Name = 'corpus-6k'
        IsCorpus = $true
        TypeCount = $CorpusScenarioTypes
    })
}

$corpusPropsPath = Join-Path $repo 'src/Acceptance/Compiled/Stunts.props'
$emitProp = if ($EmitGeneratedFiles) { "`n    <EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>" } else { '' }

foreach ($scaleDef in $scales) {
    $scaleDir = Join-Path $run $scaleDef.Name
    $effectiveTypeCount = $scaleDef.TypeCount

    foreach ($library in $librariesList) {
        $directory = Join-Path $scaleDir $library
        New-Item -ItemType Directory -Path $directory -Force | Out-Null
        $project = Join-Path $directory 'Bench.csproj'

        if ($scaleDef.IsCorpus) {
            [xml]$propsXml = Get-Content $corpusPropsPath
            $corpusVersions = @{}
            foreach ($k in $repoPackages.Keys) { $corpusVersions[$k] = $repoPackages[$k] }
            foreach ($pv in $propsXml.SelectNodes('//PackageVersion')) {
                if ($pv.Include -and $pv.Version) { $corpusVersions[$pv.Include] = $pv.Version }
            }

            $pkgRefLines = [Collections.Generic.List[string]]::new()
            switch ($library) {
                'Stunts' { $pkgRefLines.Add("    <PackageReference Include=`"Stunts`" Version=`"[$stuntsVersion]`" />") }
                'Stunts.DynamicProxy' { $pkgRefLines.Add("    <PackageReference Include=`"Stunts.DynamicProxy`" Version=`"[$dynamicVersion]`" />") }
                'Castle.DynamicProxy' { $pkgRefLines.Add("    <PackageReference Include=`"Castle.Core`" Version=`"[$castleVersion]`" />") }
            }
            foreach ($fw in $propsXml.SelectNodes('//FrameworkReference')) {
                $pkgRefLines.Add("    <FrameworkReference Include=`"$($fw.Include)`" />")
            }
            foreach ($pr in $propsXml.SelectNodes('//PackageReference')) {
                $id = $pr.Include
                $ver = $corpusVersions[$id]
                if (!$ver) { throw "Missing version for corpus package $id" }
                $attrs = "Include=`"$id`" Version=`"$ver`""
                if ($pr.IncludeAssets) { $attrs += " IncludeAssets=`"$($pr.IncludeAssets)`"" }
                if ($pr.PrivateAssets) { $attrs += " PrivateAssets=`"$($pr.PrivateAssets)`"" }
                $pkgRefLines.Add("    <PackageReference $attrs />")
            }

            @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <LangVersion>14.0</LangVersion>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>$emitProp
    <NoWarn>`$(NoWarn);CS0618;ASP5001;ASPDEPR004;ASPDEPR005;ASPDEPR006;ASPDEPR008;BL0006;CS0108;CS0612;CS0809;CS1066;CS3021;CS8424;CS8714;CS8763;CS8766;CS8767;CS8774;NBMsgPack031;NU1510;SYSLIB0003;SYSLIB0017;SYSLIB0022;SYSLIB0036;SYSLIB0047;SYSLIB0050;SYSLIB0051</NoWarn>
  </PropertyGroup>
  <ItemGroup>
$($pkgRefLines -join "`n")
  </ItemGroup>
</Project>
"@ | Set-Content $project -Encoding utf8
        }
        else {
            $pkgRef = switch ($library) {
                'Stunts' { "<PackageReference Include=`"Stunts`" Version=`"[$stuntsVersion]`" />" }
                'Stunts.DynamicProxy' { "<PackageReference Include=`"Stunts.DynamicProxy`" Version=`"[$dynamicVersion]`" />" }
                'Castle.DynamicProxy' { "<PackageReference Include=`"Castle.Core`" Version=`"[$castleVersion]`" />" }
            }
            @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <LangVersion>14.0</LangVersion>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>$emitProp
  </PropertyGroup>
  <ItemGroup>
    $pkgRef
  </ItemGroup>
</Project>
"@ | Set-Content $project -Encoding utf8
        }

        Copy-Item (Join-Path $PSScriptRoot 'Program.cs') $directory
        Write-Interceptors $directory $library
        if ($scaleDef.IsCorpus) {
            $corpusClosedCount = Write-CorpusFiles $directory $library
            $effectiveTypeCount = $corpusClosedCount + $scaleDef.TypeCount
            Write-ScenarioWorkloads $directory $scaleDef.TypeCount $library $true
        }
        else {
            Write-ScenarioWorkloads $directory $scaleDef.TypeCount $library $false
        }

        Write-Host "Restoring $($scaleDef.Name) / $library"
        $null = Invoke-DotNet @('restore', $project, '--configfile', $config, '--packages', $packages) (Join-Path $directory 'restore.log')
    }

    for ($sample = 1; $sample -le $Samples; $sample++) {
        # Rotate library order between samples to avoid systematic thermal/cache bias.
        for ($offset = 0; $offset -lt $librariesList.Count; $offset++) {
            $library = $librariesList[($offset + $sample - 1) % $librariesList.Count]
            $directory = Join-Path $scaleDir $library
            $project = Join-Path $directory 'Bench.csproj'
            $assembly = Join-Path $directory 'bin/Release/net10.0/Bench.dll'
            $cache = Join-Path $directory "cache-$sample"

            Write-Host "$($scaleDef.Name) ($effectiveTypeCount types), $library $($versions[$library]), sample $sample/$Samples"
            foreach ($build in @('Cold', 'Warm')) {
                $log = Join-Path $directory "$build-$sample.log"
                $profilePath = Join-Path $directory "$build-$sample.profile"
                $buildEnv = if ($library -eq 'Stunts') { @{ STUNTS_PROFILE = $profilePath } } else { $null }
                $wallMs = Invoke-DotNet @('build', $project, '-c', 'Release', '--no-restore', '-t:Rebuild',
                    '--disable-build-servers', '-m:1', '-p:UseSharedCompilation=false',
                    '-clp:PerformanceSummary', "-p:StuntsCacheDir=$cache") $log $buildEnv
                $compiler = Select-String -Path $log -Pattern '^\s*(\d+)\s+ms\s+Csc\s+1\s+calls?\s*$'
                if (!$compiler) { throw "Csc timing missing from $log" }
                $genMs = $null
                if (Test-Path $profilePath) {
                    $genMatch = Select-String -Path $profilePath -Pattern '^total=([0-9]+(?:\.[0-9]+)?)s?$'
                    if ($genMatch) { $genMs = [double]$genMatch.Matches[0].Groups[1].Value * 1000.0 }
                }
                Add-Result $scaleDef.Name $library $versions[$library] $effectiveTypeCount $sample 'All' "$build rebuild" `
                    $wallMs ([long]$compiler.Matches[0].Groups[1].Value) $genMs (Get-Item $assembly).Length $null $effectiveTypeCount
            }

            $log = Join-Path $directory "runtime-$sample.log"
            $processWallMs = Invoke-DotNet @($assembly, "$InstancesPerType", "$InvocationsPerMethod", "$Warmups", "$CorpusInstancesPerType") $log
            Add-Result $scaleDef.Name $library $versions[$library] $effectiveTypeCount $sample 'All' 'Process wall' `
                $processWallMs $null $null $null $null $effectiveTypeCount

            foreach ($phase in (Get-Content -Raw $log | ConvertFrom-Json)) {
                Add-Result $scaleDef.Name $library $versions[$library] $effectiveTypeCount $sample $phase.Scenario $phase.Phase `
                    $phase.WallMs $null $null $null $phase.AllocatedBytes $phase.Items
            }
        }
    }

    $summary = Import-Csv (Join-Path $run 'samples.csv') | Group-Object Scale, Library, Scenario, Metric | ForEach-Object {
        $first = $_.Group[0]
        [pscustomobject]@{
            Scale = $first.Scale
            Library = $first.Library
            Types = $first.Types
            Scenario = $first.Scenario
            Metric = $first.Metric
            MedianWallMs = Get-Median $_.Group.WallMs
            MedianCompilerMs = Get-Median $_.Group.CompilerMs
            MedianGeneratorMs = Get-Median $_.Group.GeneratorMs
            AssemblyBytes = $first.AssemblyBytes
            MedianAllocatedBytes = Get-Median $_.Group.AllocatedBytes
            Items = $first.Items
        }
    }
    $summary | Export-Csv (Join-Path $run 'summary.csv') -NoTypeInformation
    $comparison = @(Get-Comparison $summary)
    if ($comparison.Count -gt 0) {
        $comparison | Export-Csv (Join-Path $run 'comparison.csv') -NoTypeInformation
    }
}

Write-Host "`n=== Summary (Medians) ==="
$summary | Format-Table Scale, Library, Scenario, Metric, MedianWallMs, MedianCompilerMs, MedianGeneratorMs, AssemblyBytes, MedianAllocatedBytes, Items -AutoSize

if ($comparison.Count -gt 0) {
    Write-Host "`n=== Stunts (Compiled) vs Castle.DynamicProxy ==="
    $comparison | Format-Table Scale, Scenario, Metric, Stunts, StuntsDynamic, Castle, StuntsVsCastle, CastleOverStunts -AutoSize
}

Write-Host "Results: $run"
