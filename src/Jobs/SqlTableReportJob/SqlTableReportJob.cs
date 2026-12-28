using CommonJob;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using MimeKit;
using Planar.Common;
using Planar.Service.General;
using Quartz;
using SqlTableReportJob;
using System.Data;
using System.Data.Common;
using System.Diagnostics;

namespace Planar;

internal record Attendee(string FirstName, string? LastName, string Email);

public abstract class SqlTableReportJob(
    ILogger logger,
    IJobPropertyDataLayer dataLayer,
    IJobHistoryPersistenceDataLayer historyDal,
    IGroupDataLayer groupData,
    Lazy<IJobResourceDataLayer> resourceDal,
    JobMonitorUtil jobMonitorUtil,
    IClusterUtil clusterUtil) : BaseCommonJob<SqlTableReportJobProperties>(logger, dataLayer, historyDal, jobMonitorUtil, clusterUtil)
{
    private readonly IGroupDataLayer _groupData = groupData;

    public override async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await Initialize(context, cancellationToken);
            var resources = await ValidateResources(Properties, resourceDal);
            ValidateSqlTableReportJob(resources);
            _ = SafeStartMonitorDuration(context, ExecutionCancellationToken);
            var task = Generate(context, ExecutionCancellationToken);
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

    private async Task Generate(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        var attendees = await GetUsers(Properties.Group);

        using var connection = new SqlConnection(Properties.ConnectionString);
        MessageBroker.AppendLog(LogLevel.Information, $"open sql connection with connection name: {Properties.ConnectionName}");
        await connection.OpenAsync(cancellationToken);

        var table = await ExecuteSql(context, Properties, connection, cancellationToken);
        var html = GenerateHtml(Properties, table);
        html = HtmlUtil.MinifyHtml(html);
        await SendReport(html, attendees, cancellationToken);
    }

    private async Task<DataTable> ExecuteSql(IJobExecutionContext context, SqlTableReportJobProperties properties, DbConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            var cmd = connection.CreateCommand();
            var script = GetScript(context, properties);
            cmd.CommandText = script;
            cmd.CommandType = CommandType.Text;
            if (properties.Timeout != null)
            {
                cmd.CommandTimeout = Convert.ToInt32(Math.Floor(properties.Timeout.Value.TotalSeconds));
            }
            else
            {
                cmd.CommandTimeout = Convert.ToInt32(AppSettings.General.JobAutoStopSpan.TotalSeconds);
            }

            var stopwatch = new Stopwatch();
            stopwatch.Start();
            using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            stopwatch.Stop();

            var elapsedTitle =
                stopwatch.ElapsedMilliseconds < 60000 ?
                $"{stopwatch.Elapsed.Seconds}.{stopwatch.Elapsed.Milliseconds:000}ms" :
                $"{stopwatch.Elapsed:hh\\:mm\\:ss}";

            var table = ConvertDataReaderToDataTable(reader);
            var rows = table.Rows.Count;
            MessageBroker.AppendLog(LogLevel.Information, $"script executed with {rows} effected row(s). Elapsed: {elapsedTitle}");
            MessageBroker.IncreaseEffectedRows(rows);

            return table;
        }
        catch (Exception ex)
        {
            var sqlEx = new SqlTableReportJobException("fail to execute script", ex);
            _logger.LogError(ex, "fail to execute script");
            MessageBroker.AppendLog(LogLevel.Error, $"fail to execute script. {ex.Message}");
            throw sqlEx;
        }
    }

    private async Task<IEnumerable<Attendee>> GetUsers(string groupName)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(groupName))
            {
                throw new SqlTableReportJobException("No distribution group is defined in this job");
            }

            var users = await GetUsersInner(groupName);
            if (!users.Any())
            {
                throw new SqlTableReportJobException($"No users with email in group '{groupName}'");
            }

            return users;
        }
        catch (Exception ex)
        {
            throw new SqlTableReportJobException($"Fail to get users of group '{groupName}'", ex);
        }
    }

    private async Task<IEnumerable<Attendee>> GetUsersInner(string groupName)
    {
        var result = new List<Attendee>();
        var users = await _groupData.GetGroupUsers(groupName);
        var list = users
            .Where(u => !string.IsNullOrWhiteSpace(u.EmailAddress1))
            .Select(u => new Attendee(u.FirstName, u.LastName, u.EmailAddress1 ?? string.Empty));
        result.AddRange(list);

        list = users
            .Where(u => !string.IsNullOrWhiteSpace(u.EmailAddress2))
            .Select(u => new Attendee(u.FirstName, u.LastName, u.EmailAddress2 ?? string.Empty));
        result.AddRange(list);

        list = users
           .Where(u => !string.IsNullOrWhiteSpace(u.EmailAddress3))
           .Select(u => new Attendee(u.FirstName, u.LastName, u.EmailAddress3 ?? string.Empty));
        result.AddRange(list);

        return result;
    }

    private async Task SendReport(string html, IEnumerable<Attendee> attendees, CancellationToken cancellationToken)
    {
        try
        {
            var message = new MimeMessage();

            foreach (var recipient in attendees)
            {
                if (string.IsNullOrEmpty(recipient.Email)) { continue; }
                if (!IsValidEmail(recipient.Email))
                {
                    _logger.LogWarning("send sql table report warning: email address '{Email}' is not valid", recipient);
                }
                else
                {
                    message.Bcc.Add(new MailboxAddress($"{recipient.FirstName} {recipient.LastName}".Trim(), recipient.Email));
                }
            }

            message.Subject = $"Planar SQL Table Report | {Properties.Title} | {AppSettings.General.Environment}";
            var body = new BodyBuilder
            {
                HtmlBody = html,
            }.ToMessageBody();
            message.Body = body;

            var result = await SmtpUtil.SendMessage(message, cancellationToken);
            _logger.LogDebug("SMTP send result: {Message}", result);
        }
        catch (Exception ex)
        {
            throw new SqlTableReportJobException("Fail to send report", ex);
        }
    }

    private static bool IsValidEmail(string? value)
    {
        if (value == null) { return true; }
        return Consts.EmailRegex.IsMatch(value);
    }

    private static string GenerateHtml(SqlTableReportJobProperties properties, DataTable table)
    {
        try
        {
            var result = ReportGenerator.Generate(table, properties.Title);
            return result;
        }
        catch (Exception ex)
        {
            throw new SqlTableReportJobException("Fail to generate html", ex);
        }
    }

    private string GetScript(IJobExecutionContext context, SqlTableReportJobProperties properties)
    {
        var result = properties.Script;
        if (string.IsNullOrEmpty(result))
        {
            MessageBroker.AppendLog(LogLevel.Warning, $"query resource '{properties.QueryResource}' is empty");
            return string.Empty;
        }

        foreach (var item in context.MergedJobDataMap)
        {
            var key = $"{{{{{item.Key}}}}}";
            var value = Convert.ToString(item.Value);
            if (properties.Script.Contains(key))
            {
                result = result.Replace(key, value);
                MessageBroker.AppendLog(LogLevel.Information, $"  - placeholder '{key}' was replaced by value '{value}'");
            }
        }

        if (string.IsNullOrWhiteSpace(result))
        {
            MessageBroker.AppendLog(LogLevel.Warning, $"query resource '{properties.QueryResource}' has no content after placeholder replace");
        }

        return result;
    }

    private void ValidateSqlTableReportJob(IReadOnlyDictionary<string, string> resources)
    {
        try
        {
            ValidateMandatoryString(Properties.ConnectionName, nameof(Properties.ConnectionName));
            ValidateMandatoryString(Properties.QueryResource, nameof(Properties.QueryResource));
            ValidateMandatoryString(Properties.Group, nameof(Properties.Group));
            ValidateMandatoryString(Properties.Title, nameof(Properties.Title));
            Properties.ConnectionString = ValidateConnectionName(Properties.ConnectionName);

            if (!resources.TryGetValue(Properties.QueryResource ?? string.Empty, out var resource))
            {
                throw new SqlTableReportJobException($"query resource '{Properties.QueryResource}' could not be found");
            }

            Properties.Script = resource;
        }
        catch (Exception ex)
        {
            var source = nameof(ValidateSqlTableReportJob);
            MessageBroker.AppendLog(LogLevel.Error, $"fail at {source}. {ex.Message}");
            throw;
        }
    }

    private DataTable ConvertDataReaderToDataTable(DbDataReader reader)
    {
        var dataTable = new DataTable();

        // Create columns in the DataTable based on the reader's schema
        for (int i = 0; i < reader.FieldCount; i++)
        {
            dataTable.Columns.Add(reader.GetName(i), reader.GetFieldType(i));
        }

        var counter = 0;
        // Read the data from the reader and populate the DataTable
        while (reader.Read())
        {
            DataRow dataRow = dataTable.NewRow();

            for (int i = 0; i < reader.FieldCount; i++)
            {
                dataRow[i] = reader.GetValue(i);
            }

            dataTable.Rows.Add(dataRow);
            counter++;

            if (counter >= 1000)
            {
                _logger.LogWarning("max rows limit ({Counter}) reached", counter);
            }
        }

        return dataTable;
    }
}