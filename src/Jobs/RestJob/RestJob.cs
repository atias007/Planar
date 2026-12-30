using CommonJob;
using Microsoft.Extensions.Logging;
using Planar.Common;
using Planar.Common.Helpers;
using Planar.Service.General;
using RestSharp;
using RestSharp.Authenticators;
using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;

namespace Planar;

public partial class RestJob(
    ILogger logger,
    IJobPropertyDataLayer dataLayer,
    IJobHistoryPersistenceDataLayer historyDal,
    Lazy<IJobResourceDataLayer> resourceDal,
    JobMonitorUtil jobMonitorUtil,
    IClusterUtil clusterUtil) : BaseCommonJob<RestJobProperties>(logger, dataLayer, historyDal, jobMonitorUtil, clusterUtil)
{
    public override async ValueTask Execute(Quartz.IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await Initialize(context, cancellationToken);
            ValidateRestJob();
            var resources = await ValidateResources(Properties, resourceDal);
            _ = SafeStartMonitorDuration(context, ExecutionCancellationToken);
            var task = ExecuteRest(context, resources, ExecutionCancellationToken);
            await WaitForJobTask(context, task, ExecutionCancellationToken);
            StopMonitorDuration();
        }
        catch (Exception ex)
        {
            HandleException(context, ex);
        }
        finally
        {
            await FinalizeJob(context);
        }
    }

    private async Task ExecuteRest(Quartz.IJobExecutionContext context, IReadOnlyDictionary<string, string> resources, CancellationToken cancellationToken)
    {
        var options = InitializeOptions(context);
        SetProxy(options);
        SetAuthentication(options);
        using var client = new RestClient(options);
        var request = InitializeRequest();
        SetHeaders(request);
        SetFormData(request);
        await SetBody(context, request, resources);

        // Execute Rest
        var stopwatch = new Stopwatch();
        stopwatch.Start();
        var response = await client.ExecuteAsync(request, cancellationToken);
        stopwatch.Stop();

        LogExecution(stopwatch, response);
        HandleFailure(response);
    }

    private void SetAuthentication(RestClientOptions options)
    {
        if (Properties.BasicAuthentication != null)
        {
            var authenticator = new HttpBasicAuthenticator(Properties.BasicAuthentication.Username, Properties.BasicAuthentication.Password);
            options.Authenticator = authenticator;
        }
        else if (Properties.JwtAuthentication != null)
        {
            var authenticator = new JwtAuthenticator(Properties.JwtAuthentication.Token);
            options.Authenticator = authenticator;
        }
    }

    private void HandleFailure(RestResponse response)
    {
        if (!response.IsSuccessful)
        {
            MessageBroker.SafeAppendLog(LogLevel.Error, $"response fail");
            MessageBroker.SafeAppendLog(LogLevel.Error, $"error Message: {response.ErrorMessage}");

            if (response.ErrorException == null)
            {
                throw new RestJobException($"rest job fail with response status code: {response.StatusCode} {response.StatusDescription}");
            }
            else
            {
                throw new RestJobException("rest job fail", response.ErrorException);
            }
        }
    }

    private void LogExecution(Stopwatch stopwatch, RestResponse response)
    {
        MessageBroker.SafeAppendLog(LogLevel.Information, $"status code: {response.StatusCode}");
        MessageBroker.SafeAppendLog(LogLevel.Information, $"status description: {response.StatusDescription}");
        MessageBroker.SafeAppendLog(LogLevel.Information, $"response uri: {response.ResponseUri}");
        MessageBroker.SafeAppendLog(LogLevel.Information, $"duration: {FormatTimeSpan(stopwatch.Elapsed)}");

        if (Properties.LogResponseContent)
        {
            MessageBroker.SafeAppendLog(LogLevel.Information, $"response content: {response.Content}");
        }
    }

    private async Task SetBody(Quartz.IJobExecutionContext context, RestRequest request, IReadOnlyDictionary<string, string> resources)
    {
        if (string.IsNullOrWhiteSpace(Properties.BodyResource)) { return; }
        if (!resources.TryGetValue(Properties.BodyResource, out var body))
        {
            MessageBroker.AppendLog(LogLevel.Warning, $"resource '{Properties.BodyResource}' was not found");
            return;
        }

        if (string.IsNullOrWhiteSpace(body)) { return; }

        body = BodyPlaceHolders().Replace(body, m =>
        {
            var k = m.Groups[1].Value;
            var result = context.MergedJobDataMap.TryGetValue(k, out var v)
                ? Convert.ToString(v) ?? string.Empty
                : m.Value;

            MessageBroker.AppendLog(LogLevel.Information, $"  - placeholder '{k}' was replaced by value '{result}'");
            return result;
        });

        request.AddStringBody(body, DataFormat.Json);
    }

    private void SetFormData(RestRequest request)
    {
        if (Properties.FormData != null)
        {
            foreach (var h in Properties.FormData)
            {
                request.AlwaysMultipartFormData = true;
                request.AddParameter(h.Key, h.Value);
            }
        }
    }

    private void SetHeaders(RestRequest request)
    {
        if (Properties.Headers != null)
        {
            foreach (var h in Properties.Headers)
            {
                request.AddHeader(h.Key, h.Value ?? string.Empty);
            }
        }
    }

    private RestRequest InitializeRequest()
    {
        var uri = new Uri(Properties.Url, UriKind.Absolute);
        var request = new RestRequest
        {
            Resource = uri.ToString(),
            Method = Enum.Parse<Method>(Properties.Method, ignoreCase: true)
        };
        return request;
    }

    private void SetProxy(RestClientOptions options)
    {
        if (Properties.Proxy != null)
        {
            var proxy = new WebProxy
            {
                Address = string.IsNullOrEmpty(Properties.Proxy.Address) ? null : new Uri(Properties.Proxy.Address),
                UseDefaultCredentials = Properties.Proxy.UseDefaultCredentials,
                BypassProxyOnLocal = Properties.Proxy.BypassOnLocal
            };

            if (Properties.Proxy.Credentials != null)
            {
                proxy.Credentials = new NetworkCredential
                {
                    Domain = Properties.Proxy.Credentials.Domain,
                    Password = Properties.Proxy.Credentials.Password,
                    UserName = Properties.Proxy.Credentials.Username,
                };
            }

            options.Proxy = proxy;
        }
    }

    private RestClientOptions InitializeOptions(Quartz.IJobExecutionContext context)
    {
        var timeout = TriggerHelper.GetTimeout(context.Trigger) ?? AppSettings.General.JobAutoStopSpan;
        timeout = timeout.Add(TimeSpan.FromSeconds(10));

        return new RestClientOptions
        {
            Timeout = timeout,
            RemoteCertificateValidationCallback = (sender, certificate, chain, sslPolicyErrors) =>
            {
                return Properties.IgnoreSslErrors;
            },
            FollowRedirects = Properties.FollowRedirects,
            MaxRedirects = Properties.MaxRedirects,
            Expect100Continue = Properties.Expect100Continue,
            UserAgent = Properties.UserAgent,
        };
    }

    private void ValidateRestJob()
    {
        try
        {
            ValidateMandatoryString(Properties.Url, nameof(Properties.Url));
            ValidateMandatoryString(Properties.Method, nameof(Properties.Method));

            if (!Uri.TryCreate(Properties.Url, UriKind.Absolute, out _))
                throw new RestJobException($"url '{Properties.Url}' is not a valid absolute uri");

            if (!Enum.TryParse<Method>(Properties.Method, ignoreCase: true, out _))
                throw new RestJobException($"method '{Properties.Method}' is not a valid http method");
        }
        catch (Exception ex)
        {
            var source = nameof(ValidateRestJob);
            _logger.LogError(ex, "fail at {Source}", source);
            MessageBroker.AppendLog(LogLevel.Error, $"Fail at {source}. {ex.Message}");
            throw new RestJobException("Fail to validate rest job", ex);
        }
    }

    private static string FormatTimeSpan(TimeSpan timeSpan)
    {
        if (timeSpan.TotalDays >= 1)
        {
            return $"{timeSpan:\\(d\\)\\ hh\\:mm\\:ss\\.fffffff}";
        }

        return $"{timeSpan:hh\\:mm\\:ss\\.fffffff}";
    }

    [GeneratedRegex(@"\{\{(.+?)\}\}")]
    private static partial Regex BodyPlaceHolders();
}