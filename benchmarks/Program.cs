using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

var instances = int.Parse(args[0], CultureInfo.InvariantCulture);
var invocationsPerMethod = int.Parse(args[1], CultureInfo.InvariantCulture);
var warmups = int.Parse(args[2], CultureInfo.InvariantCulture);
var corpusInstances = args.Length > 3 ? int.Parse(args[3], CultureInfo.InvariantCulture) : 1;

// Captures time and managed allocations up to Main entry, including
// [ModuleInitializer] registration cost for compile-time stunts.
var startupAllocated = GC.GetTotalAllocatedBytes(precise: true);
var startupMs = Math.Max(0, (DateTime.UtcNow - Process.GetCurrentProcess().StartTime.ToUniversalTime()).TotalMilliseconds);

var results = new List<Sample>
{
    new("Startup", "All", startupMs, startupAllocated, 0),
};

// FirstUse (cold): includes first-ever proxy generation (Castle Reflection.Emit),
// first factory lookups, and JIT of the benchmarked paths.
var firstUseWorkloads = Workloads.Create(instances, invocationsPerMethod, corpusInstances);
results.AddRange(await RunBatchAsync("FirstUse", firstUseWorkloads));

if (warmups > 0)
{
    for (var i = 1; i < warmups; i++)
        _ = await RunBatchAsync("Warmup", Workloads.Create(instances, invocationsPerMethod, corpusInstances));

    var steadyWorkloads = Workloads.Create(instances, invocationsPerMethod, corpusInstances);
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();

    results.AddRange(await RunBatchAsync("Steady", steadyWorkloads));
}

Console.WriteLine(JsonSerializer.Serialize(results));

static async Task<List<Sample>> RunBatchAsync(string stage, Workload[] workloads)
{
    var groups = GroupByScenario(workloads);
    var samples = new List<Sample>(groups.Count * 2 + 1);

    var totalElapsed = 0.0;
    var totalAllocated = 0L;
    var totalItems = 0;

    foreach (var (scenario, group) in groups)
    {
        var create = MeasureCreate($"{stage}:Create", scenario, group);
        samples.Add(create);

        var invoke = await MeasureInvokeAsync($"{stage}:Invoke", scenario, group);
        samples.Add(invoke);

        totalElapsed += create.WallMs + invoke.WallMs;
        totalAllocated += create.AllocatedBytes + invoke.AllocatedBytes;
        totalItems += create.Items;
    }

    samples.Add(new Sample($"{stage}:Total", "All", totalElapsed, totalAllocated, totalItems));
    return samples;
}

static List<(string Scenario, Workload[] Workloads)> GroupByScenario(Workload[] workloads)
{
    var order = new List<string>();
    var map = new Dictionary<string, List<Workload>>(StringComparer.Ordinal);
    foreach (var workload in workloads)
    {
        if (!map.TryGetValue(workload.Scenario, out var list))
        {
            list = [];
            map[workload.Scenario] = list;
            order.Add(workload.Scenario);
        }
        list.Add(workload);
    }

    var result = new List<(string, Workload[])>(order.Count);
    foreach (var scenario in order)
        result.Add((scenario, map[scenario].ToArray()));
    return result;
}

static Sample MeasureCreate(string phase, string scenario, Workload[] workloads)
{
    var startBytes = GC.GetTotalAllocatedBytes(precise: true);
    var start = Stopwatch.GetTimestamp();
    foreach (var workload in workloads)
        workload.Create();
    var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    var allocated = GC.GetTotalAllocatedBytes(precise: true) - startBytes;
    return new Sample(phase, scenario, elapsed, allocated, SumItems(workloads));
}

static async Task<Sample> MeasureInvokeAsync(string phase, string scenario, Workload[] workloads)
{
    var startBytes = GC.GetTotalAllocatedBytes(precise: true);
    var start = Stopwatch.GetTimestamp();
    foreach (var workload in workloads)
    {
        var task = workload.InvokeAsync();
        if (!task.IsCompletedSuccessfully)
            await task;
        else
            task.GetAwaiter().GetResult();
    }
    var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    var allocated = GC.GetTotalAllocatedBytes(precise: true) - startBytes;
    return new Sample(phase, scenario, elapsed, allocated, SumItems(workloads));
}

static int SumItems(Workload[] workloads)
{
    var sum = 0;
    foreach (var workload in workloads)
        sum += workload.ItemCount;
    return sum;
}

// Keep the harness off the runtime's interface dispatch cache. Thousands of
// implementations at one call site compete with the proxy calls under test.
abstract class Workload(string scenario)
{
    public string Scenario { get; } = scenario;
    public virtual int ItemCount => 0;
    public abstract void Create();
    public virtual void Invoke() { }
    public virtual ValueTask InvokeAsync()
    {
        Invoke();
        return ValueTask.CompletedTask;
    }
}

readonly record struct Sample(string Phase, string Scenario, double WallMs, long AllocatedBytes, int Items);
