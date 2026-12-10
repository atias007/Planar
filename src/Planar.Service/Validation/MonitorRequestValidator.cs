using FluentValidation;
using Planar.API.Common.Entities;
using Planar.Common;
using Planar.Common.Helpers;
using Planar.Service.API.Helpers;
using Planar.Service.Exceptions;
using Quartz;
using System;

namespace Planar.Service.Validation;

public class MonitorRequestValidator : AbstractValidator<MonitorRequest>
{
    public MonitorRequestValidator(JobKeyHelper jobKeyHelper)
    {
        RuleFor(r => r.Title).NotEmpty().Length(5, 50);
        RuleFor(r => r.Event).NotEmpty();
        RuleFor(r => r.Event).Must(r => MonitorEventsParser.Parse(r) != null)
            .WithMessage("'{PropertyName}' has a range of values which does not include '{PropertyValue}'.");

        RuleFor(r => r.JobGroup)
            .Must((r, g, c) => JobAndGroupExists(r, jobKeyHelper, c))
            .WithMessage("{Message}");

        RuleFor(r => r.JobGroup).NotEmpty()
            .When(r => !string.IsNullOrWhiteSpace(r.JobName))
            .WithMessage("{PropertyName} must have value if Job Name is not empty");

        RuleFor(r => r.JobGroup).Empty()
            .When(r => MonitorEventsExtensions.IsSystemMonitorEvent(r.Event))
            .WithMessage(r => $"{{PropertyName}} must be null when Event Name is {r.Event}");

        RuleFor(r => r)
            .Must(r => r.HasEventArgument(out _))
            .When(r => !string.IsNullOrWhiteSpace(r.Event) && MonitorEventsExtensions.IsMonitorEventHasArguments(r.Event))
            .WithMessage(r => $"event arguments must have value when Event Id is {r.Event}");

        RuleFor(r => r)
            .Must(r => !r.HasEventArgument(out _))
            .When(r => !string.IsNullOrWhiteSpace(r.Event) && !MonitorEventsExtensions.IsMonitorEventHasArguments(r.Event))
            .WithMessage(r => $"event arguments must be empty when Event Id is {r.Event}");

        RuleFor(r => r.JobName).NotEmpty()
            .When(r => MonitorEventsExtensions.IsMonitorEventHasArguments(r.Event))
            .WithMessage(r => $"{{PropertyName}} and Job Group must have value when 'Event Id' is {r.Event}");

        RuleFor(r => r.JobName).Empty()
            .When(r => MonitorEventsExtensions.IsSystemMonitorEvent(r.Event))
            .WithMessage(r => $"{{PropertyName}} must be null when 'Event Id' is {r.Event}");
    }

    private static bool JobAndGroupExists(MonitorRequest request, JobKeyHelper jobKeyHelper, ValidationContext<MonitorRequest> context)
    {
        if (string.IsNullOrEmpty(request.JobGroup) && string.IsNullOrEmpty(request.JobName)) { return true; }

        if (string.IsNullOrEmpty(request.JobName))
        {
            var groupKey = string.IsNullOrWhiteSpace(request.JobGroup) ? new JobKey("test") : new JobKey("test", request.JobGroup);
            var result = jobKeyHelper.IsJobGroupExists(groupKey.Group).Result;
            if (!result)
            {
                context.MessageFormatter.AppendArgument("Message", $"'Job Group' {groupKey.Group} is not exists");
            }

            return result;
        }

        var key = string.IsNullOrWhiteSpace(request.JobGroup) ? new JobKey("test") : new JobKey("test", request.JobGroup);
        try
        {
            jobKeyHelper.ValidateJobExists(key).Wait();
            return true;
        }
        catch (AggregateException ex)
        {
            if (ex.Flatten().InnerException is RestNotFoundException)
            {
                context.MessageFormatter.AppendArgument("Message", $"job with key '{KeyHelper.GetKeyTitle(key)}' is not exists");
                return false;
            }

            throw;
        }
    }
}