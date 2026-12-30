using Polly;
using Polly.Retry;
using RestSharp;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Planar.CLI.Proxy;

public static class RestClientRetryExtensions
{
    private static readonly ResiliencePipeline _retry =
        new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = 3,
                Delay = TimeSpan.FromSeconds(1),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                ShouldHandle = args => ValueTask.FromResult(
                    args.Outcome.Result is RestResponse r && IsTransient(r))
            })
            .Build();

    public static async Task<RestResponse<TResponse>> ExecuteWithRetryAsync<TResponse>(
        this IRestClient client, RestRequest request, CancellationToken ct = default)
        => await _retry.ExecuteAsync(
            async token => await client.ExecuteAsync<TResponse>(request, token), ct);

    public static async Task<RestResponse> ExecuteWithRetryAsync(
        this IRestClient client, RestRequest request, CancellationToken ct = default)
        => await _retry.ExecuteAsync(
            async token => await client.ExecuteAsync(request, token), ct);

    private static bool IsTransient(RestResponse r)
    {
        // No HTTP response: network failure or timeout (not caller cancellation)
        if (r.StatusCode == 0)
            return r.ResponseStatus is ResponseStatus.Error or ResponseStatus.TimedOut;

        return (int)r.StatusCode is 408 or 429 or >= 500;
    }
}