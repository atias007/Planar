using AutoMapper;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Planar.API.Common.Entities;
using Planar.Common;
using Planar.Service.API.Helpers;
using Planar.Service.Audit;
using Planar.Service.Data;
using Planar.Service.Exceptions;
using Planar.Service.General;
using Quartz;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

namespace Planar.Service.API;

public abstract class BaseBL<TBusinessLayer, TDataLayer>(IServiceProvider serviceProvider) : BaseBL<TBusinessLayer>(serviceProvider)
    where TDataLayer : IBaseDataLayer
{
    private readonly TDataLayer _dataLayer = serviceProvider.GetRequiredService<TDataLayer>();
    protected TDataLayer DataLayer => _dataLayer;
}

public abstract class BaseBL<TBusinessLayer>(IServiceProvider serviceProvider)
{
    private readonly IHttpContextAccessor _contextAccessor = serviceProvider.GetRequiredService<IHttpContextAccessor>();
    private readonly ILogger<TBusinessLayer> _logger = serviceProvider.GetRequiredService<ILogger<TBusinessLayer>>();
    private readonly SchedulerUtil _schedulerUtil = serviceProvider.GetRequiredService<SchedulerUtil>();
    private readonly IServiceProvider _serviceProvider = serviceProvider ?? throw new PlanarJobException(nameof(serviceProvider));

    protected ClusterUtil ClusterUtil
    {
        get
        {
            var util = _serviceProvider.GetRequiredService<ClusterUtil>();
            return util;
        }
    }

    protected JobKeyHelper JobKeyHelper => _serviceProvider.GetRequiredService<JobKeyHelper>();

    protected ILogger<TBusinessLayer> Logger => _logger;

    protected IMapper Mapper => _serviceProvider.GetRequiredService<IMapper>();

    protected SchedulerUtil SchedulerUtil => _schedulerUtil;

    protected IServiceProvider ServiceProvider => _serviceProvider;

    protected int? UserId
    {
        get
        {
            return GetClaimIntValue(ClaimTypes.NameIdentifier);
        }
    }

    protected Roles UserRole
    {
        get
        {
            var value = GetClaimIntValue(ClaimTypes.Role) ?? 0;
            if (Enum.IsDefined(typeof(Roles), value))
            {
                return (Roles)value;
            }
            else
            {
                return Roles.Anonymous;
            }
        }
    }

    protected static void ValidateDuplicateApplyRequests<TSource, TKey>(
      IEnumerable<TSource> requests,
      Func<TSource, TKey> keySelector,
      string resourceName,
      string keyName)
    {
        var query = requests
            .GroupBy(keySelector)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        if (query.Count == 0) { return; }

        var names = string.Join(", ", query.Select(q => $"'{q}'"));
        throw new RestValidationException("duplicate request", $"duplicate '{resourceName}' definition. {keyName}: {names}");
    }

    protected static void ForbiddenPartialUpdateProperties(UpdateEntityRequest request, string? message, params string[] properties)
    {
        var any = Array.Exists(properties, p => string.Equals(request.PropertyName, p, StringComparison.OrdinalIgnoreCase));
        if (any)
        {
            var errorMessage = $"property '{request.PropertyName}' can not be updated";
            if (string.IsNullOrEmpty(message))
            {
                throw new RestValidationException("property name", errorMessage);
            }

            throw new RestValidationException("property name", errorMessage, errorMessage, suggestion: message);
        }
    }

    protected static async Task SetEntityProperties<T>(T entity, UpdateEntityRequest request, IValidator<T>? validator = null)
    {
        ForbiddenPartialUpdateProperties(request, null, "id");
        if (request.PropertyValue == null) { return; }

        var type = typeof(T);
        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance).ToList();
        var prop =
            properties.Find(p => string.Compare(p.Name, request.PropertyName, true) == 0) ??
            throw new RestValidationException("propertyName", $"property name '{request.PropertyName}' could not be found");

        try
        {
            var stringValue = request.PropertyValue;
            if (stringValue.Equals("[null]", StringComparison.CurrentCultureIgnoreCase)) { stringValue = null; }
            var propertyType = prop.PropertyType;

            if (Nullable.GetUnderlyingType(propertyType) != null && stringValue != null)
            {
                var value1 = Convert.ChangeType(stringValue, prop.PropertyType.GetGenericArguments()[0]);
                prop.SetValue(entity, value1);
            }
            else
            {
                var value2 = Convert.ChangeType(stringValue, prop.PropertyType);
                prop.SetValue(entity, value2);
            }
        }
        catch (Exception ex)
        {
            throw new RestValidationException($"property value", $"property value '{request.PropertyValue}' could not be set. ({ex.Message})");
        }

        if (validator != null)
        {
            await validator.ValidateAndThrowAsync(entity);
        }
    }

    protected static void TrimPropertyName(UpdateEntityRequestByName requestByName)
    {
        const char space = ' ';
        while (requestByName.PropertyName.Contains(space))
        {
            requestByName.PropertyName = requestByName.PropertyName.Replace(space.ToString(), string.Empty);
        }
    }

    protected static void TrimPropertyName(UpdateEntityRequestById requestByName)
    {
        const char space = ' ';
        while (requestByName.PropertyName.Contains(space))
        {
            requestByName.PropertyName = requestByName.PropertyName.Replace(space.ToString(), string.Empty);
        }
    }

    protected static long ValidateExistingLong(long value, string entityName)
    {
        if (value == 0)
        {
            if (string.IsNullOrEmpty(entityName))
            {
                entityName = "entity";
            }

            throw new RestNotFoundException($"{entityName} could not be found");
        }

        return value;
    }

    protected static T ValidateExistingEntity<T>(T? entity, string entityName)
        where T : class
    {
        if (entity == null)
        {
            if (string.IsNullOrEmpty(entityName))
            {
                entityName = "entity";
            }

            throw new RestNotFoundException($"{entityName} could not be found");
        }

        return entity;
    }

    protected void AuditSecuritySafe(string title, bool isWarning = false)
    {
        try
        {
            var audit = GetAuditSecurityMessage(title, isWarning);
            if (audit == null) { return; }
            var producer = Resolve<SecurityProducer>();
            producer.Publish(audit);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "fail to publish security audit with title {Title}. is warning audit: {IsWarning}", title, isWarning);
        }
    }

    protected void AuditSecuritySafe(SecurityMessage message)
    {
        try
        {
            if (message == null) { return; }
            var producer = Resolve<SecurityProducer>();
            producer.Publish(message);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "fail to publish security audit with title {Title}. is warning audit: {IsWarning}", message.Title, message.IsWarning);
        }
    }

    protected SecurityMessage? GetAuditSecurityMessage(string title, bool isWarning = false)
    {
        try
        {
            var context = Resolve<IHttpContextAccessor>();

            var audit = new SecurityMessage(context)
            {
                Title = title,
                IsWarning = isWarning
            };

            return audit;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "fail to get security audit message with title {Title}. is warning audit: {IsWarning}", title, isWarning);
            return null;
        }
    }

    protected int? GetClaimIntValue(string claimType)
    {
        var context = _contextAccessor.HttpContext;
        if (context?.User?.Claims == null) { return null; }
        var claim = context.User.Claims.FirstOrDefault(c => c.Type == claimType);
        if (claim == null) { return null; }
        var strValue = claim.Value;
        if (string.IsNullOrWhiteSpace(strValue)) { return null; }
        if (int.TryParse(strValue, out int value)) { return value; }
        return RoleHelper.GetRoleValue(strValue);
    }

    protected async Task<IScheduler> GetScheduler(CancellationToken cancellationToken = default) => await _schedulerUtil.SchedulerFactory.GetScheduler(cancellationToken);

    protected T Resolve<T>()
        where T : notnull
    {
        return _serviceProvider.GetRequiredService<T>();
    }

    protected T? ResolveOptionally<T>()
        where T : notnull
    {
        return _serviceProvider.GetService<T>();
    }

    protected async Task<ITrigger> ValidateExistingTrigger(TriggerKey entity, string triggerId)
    {
        var scheduler = await GetScheduler();
        return await scheduler.GetTrigger(entity) ?? throw new RestNotFoundException($"trigger with id '{triggerId}' could not be found");
    }

    protected static async Task<IEnumerable<KeyValuePair<string, string>>> GetApplyYamls(HttpContext httpContext, params List<string> kinds)
    {
        // Validate YAML content type
        var contentType = httpContext.Request.ContentType ?? string.Empty;
        if (!contentType.Contains("yaml", StringComparison.OrdinalIgnoreCase))
        {
            throw new RestValidationException("contentType", $"Unsupported content type: {contentType}");
        }

        // Read body content
        using var reader = new StreamReader(httpContext.Request.Body);
        var content = await reader.ReadToEndAsync(httpContext.RequestAborted);
        if (string.IsNullOrWhiteSpace(content))
        {
            throw new RestValidationException("request body", "request body is empty");
        }

        // Split content to individual YAML documents
        List<KeyValuePair<string, string>> yamls;
        try
        {
            yamls = YmlUtil.SplitByKind(content);
        }
        catch (Exception ex)
        {
            throw new RestValidationException("yaml", $"fail to convert the content to yaml format\r\n{ex.Message}");
        }

        // Convert YAML documents to key-value pairs and validate kind
        var result = new List<KeyValuePair<string, string>>();
        KeyValuePair<string, string> currentYaml = default;

        try
        {
            for (var i = 0; i < yamls.Count; i++)
            {
                currentYaml = yamls[i];
                ValidateKind(kinds, currentYaml.Key);
                if (string.IsNullOrWhiteSpace(currentYaml.Value)) { continue; }
                result.Add(new KeyValuePair<string, string>(currentYaml.Key, currentYaml.Value));
            }
        }
        catch (Exception ex)
        {
            var source = YmlUtil.GetApplySource(currentYaml.Value);
            if (string.IsNullOrWhiteSpace(source))
            {
                throw new RestValidationException("yaml", $"fail to map yaml to apply request\r\n{ex.Message}");
            }
            else
            {
                throw new RestValidationException(source, $"fail to map content of file: {source} to apply request\r\n{ex.Message}");
            }
        }

        return result;
    }

    protected async Task<IReadOnlyCollection<T>> GetApplyEntities<T>(
        IEnumerable<KeyValuePair<string, string>> yamls,
        string kind,
        CancellationToken cancellationToken,
        bool withValidation = true)
        where T : class, IApplyRequest
    {
        var validator = withValidation ? ResolveOptionally<IValidator<T>>() : null;
        var entities = new List<T>();
        var currentResource = string.Empty;

        try
        {
            foreach (var y in yamls)
            {
                currentResource = YmlUtil.GetApplySource(y.Value);
                var entity = YmlUtil.Deserialize<T>(y.Value);
                if (entity == null) { continue; }
                if (validator != null)
                {
                    await validator.ValidateAndThrowAsync(entity, cancellationToken);
                }

                ValidateUnmatched<T>(y.Value);

                entities.Add(entity);
            }
        }
        catch (RestValidationException rv_ex)
        {
            throw CreateValidationException(rv_ex, currentResource, kind);
        }
        catch (ValidationException v_ex)
        {
            throw CreateValidationException(v_ex, currentResource, kind);
        }
        catch (Exception ex)
        {
            if (string.IsNullOrWhiteSpace(currentResource))
            {
                throw new RestValidationException("yaml", $"Fail to map yaml to '{kind}' request\r\n{ex.Message}");
            }

            throw new RestValidationException("yaml", $"Fail to map resource '{currentResource}' to '{kind}' request\r\n{ex.Message}");
        }

        return entities;
    }

    private static RestValidationException CreateValidationException(RestValidationException ex, string? resource, string kind)
    {
        if (string.IsNullOrWhiteSpace(resource)) { return ex; }
        if (ex.TotalErrors == 0 && string.IsNullOrWhiteSpace(ex.Message)) { return ex; }

        var title = $"Fail to validate resource '{resource}' to '{kind}' request";
        if (ex.TotalErrors == 0 && !string.IsNullOrWhiteSpace(ex.Message))
        {
            return new RestValidationException("yaml", $"{title}\r\n{ex.Message}");
        }

        var errors = ex.Errors.Select(e => e.Detail.SelectMany(d => d)).ToList();
        errors.Insert(0, title);
        var details = string.Join(Environment.NewLine, errors);

        return new RestValidationException("yaml", details);
    }

    private static RestValidationException CreateValidationException(ValidationException ex, string? resource, string kind)
    {
        if (string.IsNullOrWhiteSpace(resource)) { throw ex; }
        if (!ex.Errors.Any() && string.IsNullOrWhiteSpace(ex.Message)) { throw ex; }

        var title = $"Fail to validate resource '{resource}' to '{kind}' request";
        if (!ex.Errors.Any() && !string.IsNullOrWhiteSpace(ex.Message))
        {
            return new RestValidationException("yaml", $"{title}\r\n{ex.Message}");
        }

        var errors = ex.Errors.Select(e => e.ErrorMessage).ToList();
        errors.Insert(0, title);
        var details = string.Join(Environment.NewLine, errors);

        return new RestValidationException("yaml", details);
    }

    protected static void ValidateUnmatched<T>(string yaml)
    {
        var unmatched = YmlUtil.GetUnmatchedMessage<T>(yaml);
        if (string.IsNullOrWhiteSpace(unmatched)) { return; }
        throw new RestValidationException("yaml", unmatched);
    }

    protected static async Task ValidateEntityCount(IEntityCount entityCount, string entityName, int max)
    {
        var count = await entityCount.Count();
        if (count >= max)
        {
            throw new RestValidationException("entity count", $"Maximum number of '{entityName}' entities is reached. Current count: {count}, maximum allowed: {max}");
        }
    }

    private static void ValidateKind(List<string>? kinds, string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new RestValidationException("kind", "kind property is missing of empty");
        }

        if (kinds == null || kinds.Count == 0) { return; }

        if (!kinds.Contains(key, StringComparer.OrdinalIgnoreCase))
        {
            throw new RestValidationException("kind", $"Unexpected kind: {key}");
        }
    }
}