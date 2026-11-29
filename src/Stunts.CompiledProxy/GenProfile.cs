using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Stunts
{
    /// <summary>
    /// Instance-scoped profiler for a single stunt generation run, enabled when
    /// the <c>STUNTS_PROFILE</c> environment variable specifies an output file path.
    /// </summary>
    sealed class GenProfile
    {
        readonly ConcurrentDictionary<string, StrongBox<long>> steps = new();
        readonly string? path;
        readonly Stopwatch clock = new();
        long mark;

        public long Discover;
        public long Cache;
        public long Process;
        public long Normalize;
        public long Register;
        public int Metadata;
        public int Hits;
        public int Misses;

        GenProfile(string? path)
        {
            this.path = path;
            if (path != null)
            {
                clock.Start();
                mark = clock.ElapsedTicks;
            }
        }

        public bool IsEnabled => path != null;

        public static GenProfile Start() => Start(Environment.GetEnvironmentVariable("STUNTS_PROFILE"));

        internal static GenProfile Start(string? path) => new GenProfile(path);

        public void Step(string name, long ticks)
        {
            if (path == null || ticks <= 0)
                return;

            var box = steps.GetOrAdd(name, static _ => new StrongBox<long>());
            Interlocked.Add(ref box.Value, ticks);
        }

        public void Mark()
        {
            if (path != null)
                mark = clock.ElapsedTicks;
        }

        public void Add(ref long bucket)
        {
            if (path == null)
                return;

            var now = clock.ElapsedTicks;
            bucket += now - mark;
            mark = now;
        }

        public void Write(int generated)
        {
            if (path == null)
                return;

            File.WriteAllText(path, FormatReport(generated));
        }

        internal string FormatReport(int generated)
        {
            var total = clock.ElapsedTicks;
            var lines = new List<string>
            {
                "generated=" + generated,
                "metadata=" + Metadata,
                "hits=" + Hits,
                "misses=" + Misses,
                "discover=" + Seconds(Discover),
                "cache=" + Seconds(Cache),
                "process=" + Seconds(Process),
                "normalize=" + Seconds(Normalize),
                "register=" + Seconds(Register),
                "other=" + Seconds(total - Discover - Cache - Process - Normalize - Register),
                "total=" + Seconds(total),
            };
            foreach (var step in steps.OrderByDescending(pair => pair.Value.Value))
                lines.Add("cpu." + step.Key + "=" + Seconds(step.Value.Value));
            return string.Join("\n", lines);
        }

        static string Seconds(long ticks) => (ticks / (double)Stopwatch.Frequency).ToString("0.000");
    }
}
