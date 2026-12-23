using Core.JsonConvertor;
using Newtonsoft.Json;
using Planar.CLI.DataProtect;
using Polly;
using Polly.Retry;
using RestSharp;
using RestSharp.Serializers.NewtonsoftJson;
using Spectre.Console;
using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace Planar.CLI.Proxy;

internal static class RestProxy
{
    private static readonly Lock _lock = new();
    private static RestClient? _client;
    public static string Host { get; set; } = ConnectUtil.DefaultHost;
    public static int Port { get; set; } = ConnectUtil.DefaultPort;
    public static bool SecureProtocol { get; set; }
    internal static Uri BaseUri => new UriBuilder(Schema, Host, Port).Uri;

    private static RestClient Proxy
    {
        get
        {
            if (_client != null) { return _client; }
            lock (_lock)
            {
                if (_client != null) { return _client; }
                var options = new RestClientOptions
                {
                    BaseUrl = BaseUri,
                    Timeout = TimeSpan.FromMilliseconds(60_000),
                    UserAgent = $"{Consts.CliUserAgent}{Program.Version}"
                };

                var serOptions = new JsonSerializerSettings();
                serOptions.Converters.Add(new NewtonsoftTimeSpanConverter());
                serOptions.Converters.Add(new NewtonsoftNullableTimeSpanConverter());

                _client = new RestClient(
                    options: options,
                    configureSerialization: s => s.UseNewtonsoftJson(serOptions),
                    configureDefaultHeaders: c =>
                    {
                        c.Add(Consts.CliUserName, Environment.UserName);
                        c.Add(Consts.CliUserDomainName, Environment.UserDomainName);
                    });

                if (!string.IsNullOrEmpty(LoginProxy.Token))
                {
                    _client.AddDefaultHeader("Authorization", $"Bearer {LoginProxy.Token}");
                }

                return _client;
            }
        }
    }

    private static string Schema => GetSchema(SecureProtocol);

    public static void Flush()
    {
        lock (_lock)
        {
            _client = null;
        }
    }

    public static async Task<RestResponse<TResponse>> Invoke<TResponse>(RestRequest request, CancellationToken cancellationToken)
    {
        var task = InvokeInner<TResponse>(request, cancellationToken);
        var result = await task.Spinner();
        return result;
    }

    public static async Task<RestResponse> Invoke(RestRequest request, CancellationToken cancellationToken)
    {
        var task = InvokeInner(request, cancellationToken);
        var result = await task.Spinner();
        return result;
    }

    public static Task<RestResponse<TResponse>> InvokeWithoutSpinner<TResponse>(RestRequest request, CancellationToken cancellationToken)
    {
        return InvokeInner<TResponse>(request, cancellationToken);
    }

    public static Task<RestResponse> InvokeWithoutSpinner(RestRequest request, CancellationToken cancellationToken)
    {
        return InvokeInner(request, cancellationToken);
    }

    internal static string GetSchema(bool secureProtocol)
    {
        return secureProtocol ? "https" : "http";
    }

    public static async Task<RestResponse> InvokeInner(RestRequest request, CancellationToken cancellationToken)
    {
        SetDefaultRequestTimeout(request);
        var response = await Proxy.ExecuteWithRetryAsync(request, cancellationToken);
        if (await RefreshToken(response, cancellationToken))
        {
            response = await Proxy.ExecuteWithRetryAsync(request, cancellationToken);
        }

        return response;
    }

    public static async Task<RestResponse<TResponse>> InvokeInner<TResponse>(RestRequest request, CancellationToken cancellationToken)
    {
        SetDefaultRequestTimeout(request);
        var response = await Proxy.ExecuteWithRetryAsync<TResponse>(request, cancellationToken);
        if (await RefreshToken(response, cancellationToken))
        {
            response = await Proxy.ExecuteWithRetryAsync<TResponse>(request, cancellationToken);
        }

        return response;
    }

    private static async Task<bool> RefreshToken(RestResponse response, CancellationToken cancellationToken)
    {
        if (!LoginProxy.IsAuthorized) { return false; }
        if (response.StatusCode != HttpStatusCode.Unauthorized) { return false; }

        var reloginResponse = await LoginProxy.Relogin(cancellationToken);
        return reloginResponse.IsSuccessful;
    }

    private static void SetDefaultRequestTimeout(RestRequest request)
    {
        if (request.Timeout == TimeSpan.Zero)
        {
            request.Timeout = TimeSpan.FromMilliseconds(10_000);
        }
    }

    private static bool IsTransient(RestResponse r)
    {
        // No HTTP response: network failure or timeout (not caller cancellation)
        if (r.StatusCode == 0)
        {
            return r.ResponseStatus is ResponseStatus.Error or ResponseStatus.TimedOut;
        }

        return (int)r.StatusCode is 408 or 429 or >= 500;
    }
}