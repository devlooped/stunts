using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Polly;
using Polly.Retry;
using Polly.Timeout;
using Stunts;
using Xunit;

namespace Samples.Resilience
{
    public class ResilienceTests
    {
        [Fact]
        public async Task RetriesTransientFailures()
        {
            var weather = new FlakyWeather { Failures = 2 };
            IWeather stunt = Create(weather, new ResiliencePipelineBuilder()
                .AddRetry(new RetryStrategyOptions
                {
                    ShouldHandle = new PredicateBuilder().Handle<InvalidOperationException>(),
                    MaxRetryAttempts = 3,
                    Delay = TimeSpan.FromMilliseconds(10),
                })
                .Build());

            Assert.Equal(21, await stunt.GetTemperatureAsync("Buenos Aires", CancellationToken.None));
            Assert.Equal(3, weather.Calls);
        }

        [Fact]
        public async Task TimesOutEachAttempt()
        {
            // The first attempt never completes on its own: the timeout cancels the token it got.
            var weather = new FlakyWeather { Hangs = 1 };
            IWeather stunt = Create(weather, new ResiliencePipelineBuilder()
                .AddRetry(new RetryStrategyOptions
                {
                    ShouldHandle = new PredicateBuilder().Handle<TimeoutRejectedException>(),
                    Delay = TimeSpan.Zero,
                })
                .AddTimeout(TimeSpan.FromMilliseconds(100))
                .Build());

            Assert.Equal(21, await stunt.GetTemperatureAsync("Buenos Aires", CancellationToken.None));
            Assert.Equal(2, weather.Tokens.Count);
            Assert.NotEqual(weather.Tokens[0], weather.Tokens[1]);
            Assert.True(weather.Tokens[0].IsCancellationRequested);
        }

        [Fact]
        public async Task CallerCancellationCancelsTheCall()
        {
            var weather = new FlakyWeather { Hangs = int.MaxValue };
            IWeather stunt = Create(weather, new ResiliencePipelineBuilder()
                .AddRetry(new RetryStrategyOptions { Delay = TimeSpan.Zero })
                .Build());
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

            var call = stunt.GetTemperatureAsync("Buenos Aires", cancellation.Token);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
            Assert.True(call.IsCanceled);
            Assert.Equal(1, weather.Calls);
        }

        [Fact]
        public void RetriesSynchronousMembers()
        {
            var weather = new FlakyWeather { Failures = 1 };
            IWeather stunt = Create(weather, new ResiliencePipelineBuilder()
                .AddRetry(new RetryStrategyOptions
                {
                    ShouldHandle = new PredicateBuilder().Handle<InvalidOperationException>(),
                    Delay = TimeSpan.Zero,
                })
                .Build());

            Assert.Equal(60, stunt.GetHumidity("Buenos Aires"));
            Assert.Equal(2, weather.Calls);
        }

        static IWeather Create(IWeather target, ResiliencePipeline pipeline)
        {
            var stunt = Stunt.For<IWeather>();
            stunt.AddBehavior(new ResilienceBehavior(pipeline));
            stunt.AddBehavior(new TargetBehavior(target));
            return stunt.ToObject();
        }

        public interface IWeather
        {
            Task<int> GetTemperatureAsync(string city, CancellationToken cancellation);

            int GetHumidity(string city);
        }

        class FlakyWeather : IWeather
        {
            public int Calls;
            public int Failures;
            public int Hangs;
            public List<CancellationToken> Tokens = new();

            public async Task<int> GetTemperatureAsync(string city, CancellationToken cancellation)
            {
                Tokens.Add(cancellation);
                if (++Calls <= Hangs)
                    await Task.Delay(Timeout.Infinite, cancellation);
                if (Calls <= Failures)
                    throw new InvalidOperationException("Try again.");

                return 21;
            }

            public int GetHumidity(string city)
                => ++Calls <= Failures ? throw new InvalidOperationException("Try again.") : 60;
        }
    }
}
