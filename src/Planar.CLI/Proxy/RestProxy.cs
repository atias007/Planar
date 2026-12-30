using Core.JsonConvertor;
using Newtonsoft.Json;
using Planar.CLI.DataProtect;
using RestSharp;
using RestSharp.Serializers.NewtonsoftJson;
using Spectre.Console;
using System;
using System.IO;
using System.Net;
using System.Net.Http;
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
    private readonly static string PlanarUserAgent = $"{Consts.CliUserAgent}{Program.Version}";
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
                    UserAgent = PlanarUserAgent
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

    public static async Task<HttpResponseMessage> ExecuteStream(string path, Action<string> action, CancellationToken cancellationToken)
    {
        var task = ExecuteStreamInner(path, action, cancellationToken);
        var result = await task.Spinner();
        return result;
    }

    private static async Task<HttpResponseMessage> ExecuteStreamInner(string path, Action<string> action, CancellationToken cancellationToken)
    {
        var builder = new UriBuilder(BaseUri) { Path = path };
        using var client = new HttpClient();

        // add to client default header
        client.DefaultRequestHeaders.UserAgent.ParseAdd(PlanarUserAgent);
        client.DefaultRequestHeaders.Add(Consts.CliUserName, Environment.UserName);
        client.DefaultRequestHeaders.Add(Consts.CliUserDomainName, Environment.UserDomainName);

        if (!string.IsNullOrEmpty(LoginProxy.Token))
        {
            client.DefaultRequestHeaders.Add("Authorization", $"Bearer {LoginProxy.Token}");
        }

        var uri = builder.Uri;
        client.Timeout = TimeSpan.FromSeconds(10);
        var httpRequest = new HttpRequestMessage(HttpMethod.Get, uri);

        var response = await client.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (await RefreshToken(response.StatusCode, cancellationToken))
        {
            response = await client.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }

        if (!response.IsSuccessStatusCode) { return response; }

        using var body = await response.Content.ReadAsStreamAsync(cancellationToken).Spinner();
        using var reader = new StreamReader(body);

        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } value)
        {
            if (value == null) { break; }
            action(value);
        }

        return response;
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
        var response =
            IsIdempotent(request) ?
            await Proxy.ExecuteWithRetryAsync(request, cancellationToken) :
            await Proxy.ExecuteAsync(request, cancellationToken);

        if (await RefreshToken(response.StatusCode, cancellationToken))
        {
            response =
                IsIdempotent(request) ?
                await Proxy.ExecuteWithRetryAsync(request, cancellationToken) :
                await Proxy.ExecuteAsync(request, cancellationToken);
        }

        return response;
    }

    public static async Task<RestResponse<TResponse>> InvokeInner<TResponse>(RestRequest request, CancellationToken cancellationToken)
    {
        SetDefaultRequestTimeout(request);
        var response =
            IsIdempotent(request) ?
            await Proxy.ExecuteWithRetryAsync<TResponse>(request, cancellationToken) :
            await Proxy.ExecuteAsync<TResponse>(request, cancellationToken);

        if (await RefreshToken(response.StatusCode, cancellationToken))
        {
            response =
                IsIdempotent(request) ?
                await Proxy.ExecuteWithRetryAsync<TResponse>(request, cancellationToken) :
                await Proxy.ExecuteAsync<TResponse>(request, cancellationToken);
        }

        return response;
    }

    private static async Task<bool> RefreshToken(HttpStatusCode statusCode, CancellationToken cancellationToken)
    {
        if (!LoginProxy.IsAuthorized) { return false; }
        if (statusCode != HttpStatusCode.Unauthorized) { return false; }

        var re_login_response = await LoginProxy.Relogin(cancellationToken);
        return re_login_response.IsSuccessful;
    }

    private static void SetDefaultRequestTimeout(RestRequest request)
    {
        if (request.Timeout == TimeSpan.Zero)
        {
            request.Timeout = TimeSpan.FromMilliseconds(10_000);
        }
    }

    private static bool IsIdempotent(RestRequest request)
    {
        return request.Method is Method.Get;
    }
}