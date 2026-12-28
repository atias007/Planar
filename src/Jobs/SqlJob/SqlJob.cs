using CommonJob;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Planar.Common;
using Planar.Service.General;
using Quartz;
using SqlJob;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Planar;

public abstract class SqlJob(
    ILogger logger,
    IJobPropertyDataLayer dataLayer,
    IJobHistoryPersistenceDataLayer historyDal,
    Lazy<IJobResourceDataLayer> resourceDal,
    JobMonitorUtil jobMonitorUtil,
    IClusterUtil clusterUtil) : BaseCommonJob<SqlJobProperties>(logger, dataLayer, historyDal, jobMonitorUtil, clusterUtil)
{
    private readonly List<SqlJobException> _exceptions = [];

    public override async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await Initialize(context, cancellationToken);
            var resources = await ValidateResources(Properties, resourceDal);
            ValidateSqlJob(resources);
            _ = SafeStartMonitorDuration(context, ExecutionCancellationToken);
            var task = ExecuteSql(context, ExecutionCancellationToken);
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

    private static List<string> GetConnectionNames(List<SqlStep> steps, string? defaultConnectionName)
    {
        var items = new List<string>();
        items.AddRange(steps.Select(p => p.ConnectionName ?? string.Empty));
        if (!string.IsNullOrWhiteSpace(defaultConnectionName))
        {
            items.Add(defaultConnectionName);
        }

        var connections = items
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Distinct()
                .ToList();

        return connections;
    }

#pragma warning disable S3776 // Cognitive Complexity of methods should not be too high

    private async Task ExecuteSql(IJobExecutionContext context, CancellationToken cancellationToken)
#pragma warning restore S3776 // Cognitive Complexity of methods should not be too high
    {
        Properties.Steps ??= [];

        if (Properties.Steps.Count == 0)
        {
            MessageBroker.AppendLog(LogLevel.Warning, "sql job has not steps");
            return;
        }

        var total = Properties.Steps.Count;
        MessageBroker.AppendLog(LogLevel.Information, $"start sql job with {total} steps");

        DbConnection? singleConnection = null;
        DbTransaction? transaction = null;

        var connections = GetConnectionNames(Properties.Steps, Properties.DefaultConnectionName);
        var isSingleConnection = connections.Count == 1;

        try
        {
            if (isSingleConnection)
            {
                var connString = ValidateConnectionName(connections[0]);
                singleConnection = await OpenSqlConnection(connections[0], connString, cancellationToken);
                if (Properties.Transaction)
                {
                    var isolation = Properties.TransactionIsolationLevel ?? IsolationLevel.Unspecified;
                    transaction = await singleConnection.BeginTransactionAsync(isolation, cancellationToken);
                }
            }
            else
            {
                if (Properties.Transaction)
                {
                    MessageBroker.AppendLog(LogLevel.Warning, "transaction is not allowed when using multiple connections. no transaction will be used.");
                    return;
                }
            }

            await ExecuteSqlInner(context, singleConnection, transaction, total, cancellationToken);

            if (transaction != null)
            {
                await transaction.CommitAsync(cancellationToken);
                MessageBroker.AppendLog(LogLevel.Information, "commit transaction");
            }
        }
        catch
        {
            if (transaction != null)
            {
                await transaction.RollbackAsync(cancellationToken);
                MessageBroker.AppendLog(LogLevel.Warning, "rollback transaction due to error in one of the steps");
            }
            throw;
        }
        finally
        {
            await SafeInvoke(async () => { if (transaction != null) { await transaction.DisposeAsync(); } });
            await SafeInvoke(async () => { if (singleConnection != null) { await singleConnection.CloseAsync(); } });
            await SafeInvoke(async () => { if (singleConnection != null) { await singleConnection.DisposeAsync(); } });
        }
    }

    private async Task ExecuteSqlInner(
        IJobExecutionContext context,
        DbConnection? singleConnection,
        DbTransaction? transaction,
        int total,
        CancellationToken cancellationToken)
    {
        if (Properties.Steps == null) { Properties.Steps = []; }

        var counter = 0;

        foreach (var step in Properties.Steps)
        {
            await ExecuteSqlStep(context, step, singleConnection, transaction, cancellationToken);
            counter++;
            var progress = Convert.ToByte(counter * 100.0 / total);

            try
            {
                MessageBroker.UpdateProgress(progress, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Fail to update job progress");
            }
        }

        if (_exceptions.Count != 0)
        {
            _exceptions.Clear();
            throw new AggregateException("there is one or more error(s) in sql job steps. See inner exceptions for more details", _exceptions);
        }
    }

    private async Task ExecuteSqlStep(IJobExecutionContext context, SqlStep step, DbConnection? singleConnection, DbTransaction? transaction, CancellationToken cancellationToken)
    {
        var (connection, toBeDispose) = await GetDbConnection(step, singleConnection, cancellationToken);

        try
        {
            MessageBroker.AppendLog(LogLevel.Information, $"start execute step name '{step.Name}'...");

            using var cmd = connection.CreateCommand();
            var script = GetScript(context, step);
            cmd.CommandText = script;
            cmd.CommandType = CommandType.Text;
            if (step.Timeout != null)
            {
                cmd.CommandTimeout = Convert.ToInt32(Math.Floor(step.Timeout.Value.TotalSeconds));
            }

            if (transaction != null)
            {
                cmd.Transaction = transaction;
            }

            var stopwatch = new Stopwatch();
            stopwatch.Start();
            var rows = await ExecuteCommand(cmd, step, cancellationToken);
            stopwatch.Stop();
            if (rows == -1) { rows = null; }
            var elapsedTitle =
                stopwatch.ElapsedMilliseconds < 60000 ?
                $"{stopwatch.Elapsed.Seconds}.{stopwatch.Elapsed.Milliseconds:000} seconds" :
                $"{stopwatch.Elapsed:hh\\:mm\\:ss}";

            var strRows = rows == null ? "no" : rows.GetValueOrDefault().ToString(CultureInfo.CurrentCulture);
            MessageBroker.AppendLog(LogLevel.Information, $"step name '{step.Name}' executed with {strRows} effected row(s). Elapsed: {elapsedTitle}");
            if (rows.HasValue)
            {
                MessageBroker.IncreaseEffectedRows(rows.Value);
            }
        }
        catch (Exception ex)
        {
            HandleStepException(step, ex);
        }
        finally
        {
            if (toBeDispose)
            {
                await SafeInvoke(async () => { if (connection != null) { await connection.CloseAsync(); } });
                await SafeInvoke(async () => { if (connection != null) { await connection.DisposeAsync(); } });
            }
        }
    }

    private async Task<int?> ExecuteCommand(DbCommand command, SqlStep step, CancellationToken cancellationToken)
    {
        using var reader = await command.ExecuteReaderAsync(cancellationToken);

        switch (step.GetEffectedRowsSource())
        {
            default:
                // === case EffectedRowsSourceMembers.Default ===
                if (step.LogResultSet)
                {
                    MessageBroker.AppendLog(LogLevel.Warning, "log result set is disabled if the effected rows source is: default. use none or scalar");
                }

                return reader.RecordsAffected;

            case EffectedRowsSourceMembers.Scalar:
            case EffectedRowsSourceMembers.None:
                return await WriteReaderToLog(reader, step, cancellationToken);
        }
    }

#pragma warning disable S3776 // Cognitive Complexity of methods should not be too high

    protected async Task<int?> WriteReaderToLog(DbDataReader reader, SqlStep step, CancellationToken cancellationToken)
#pragma warning restore S3776 // Cognitive Complexity of methods should not be too high
    {
        int? result = null;
        if (!step.LogResultSet)
        {
            do
            {
                if (!await reader.ReadAsync(cancellationToken)) { continue; }
                var strResult = Convert.ToString(reader.GetValue(0));
                if (int.TryParse(strResult, CultureInfo.CurrentCulture, out var iResult))
                {
                    result = iResult;
                }
            } while (await reader.NextResultAsync(cancellationToken));

            return result;
        }

        if (reader.FieldCount == 0) { return null; }
        var data = new List<(string? Table, object? Scalar)>();
        do
        {
            var table = reader.ToAsciiTable(out var scalar);
            data.Add((table, scalar));
        } while (await reader.NextResultAsync(cancellationToken));

        if (data.Count == 0) { return null; }

        if (step.GetEffectedRowsSource() == EffectedRowsSourceMembers.Scalar)
        {
            var (_, scalar) = data.LastOrDefault();
            var strLast = Convert.ToString(scalar);
            if (int.TryParse(strLast, CultureInfo.CurrentCulture, out var iResult))
            {
                result = iResult;
            }
        }

        foreach (var (table, _) in data)
        {
            if (string.IsNullOrWhiteSpace(table)) { continue; }
            MessageBroker.AppendLog(LogLevel.Information, Environment.NewLine + table);
        }

        return result;
    }

    private async Task<(DbConnection Connection, bool toBeDispose)> GetDbConnection(SqlStep step, DbConnection? singleConnection, CancellationToken cancellationToken)
    {
        DbConnection? connection = null;
        var finalizeConnection = false;
        try
        {
            if (string.IsNullOrWhiteSpace(step.ConnectionString))
            {
                if (singleConnection == null) { throw new SqlJobException($"no connection string defined for step name '{step.Name}' and no default connection"); }
                connection = singleConnection;
            }
            else
            {
                finalizeConnection = true;
                connection = await OpenSqlConnection(step.ConnectionName, step.ConnectionString, cancellationToken);
            }

            return new(connection, finalizeConnection);
        }
        catch (Exception)
        {
            await SafeInvoke(async () => { if (connection != null) { await connection.DisposeAsync(); } });
            throw;
        }
    }

    private async Task<SqlConnection> OpenSqlConnection(string? name, string? connectionString, CancellationToken cancellationToken)
    {
        name ??= "[no name]";

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new SqlJobException($"connection string for connection name: {name} is empty");
        }

        try
        {
            var connection = new SqlConnection(connectionString);
            MessageBroker.AppendLog(LogLevel.Information, $"open sql connection with connection name: {name}");
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
        catch (Exception ex)
        {
            throw new SqlJobException($"fail to open sql connection with connection name: {name}", ex);
        }
    }

    private string GetScript(IJobExecutionContext context, SqlStep step)
    {
        var result = step.Script;
        if (string.IsNullOrEmpty(result))
        {
            MessageBroker.AppendLog(LogLevel.Warning, $"query resource '{step.QueryResource}' in step '{step.Name}' is empty");
            return string.Empty;
        }

        foreach (var item in context.MergedJobDataMap)
        {
            var key = $"{{{{{item.Key}}}}}";
            var value = Convert.ToString(item.Value);
            if (step.Script.Contains(key))
            {
                result = result.Replace(key, value);
                MessageBroker.AppendLog(LogLevel.Information, $"  - placeholder '{key}' was replaced by value '{value}'");
            }
        }

        if (string.IsNullOrWhiteSpace(result))
        {
            MessageBroker.AppendLog(LogLevel.Warning, $"query resource '{step.QueryResource}' in step '{step.Name}' has no content after placeholder replace");
        }

        return result;
    }

    private void HandleStepException(SqlStep step, Exception ex)
    {
        var sqlEx = new SqlJobException($"fail to execute step name '{step.Name}'", ex);
        _logger.LogError(ex, "fail to execute step name {Name}", step.Name);
        MessageBroker.AppendLog(LogLevel.Error, $"fail to execute step name '{step.Name}'. {ex.Message}");
        if (Properties.ContinueOnError)
        {
            _exceptions.Add(sqlEx);
        }
        else
        {
            throw sqlEx;
        }
    }

    private void ValidateSqlJob(IReadOnlyDictionary<string, string> resources)
    {
        try
        {
            Properties.DefaultConnectionString = ValidateConnectionName(Properties.DefaultConnectionName);
            Properties.Steps?.ForEach(step => ValidateSqlStep(step, resources));
        }
        catch (Exception ex)
        {
            var source = nameof(ValidateSqlJob);
            _logger.LogError(ex, "fail at {Source}", source);
            MessageBroker.AppendLog(LogLevel.Error, $"fail at {source}. {ex.Message}");
            throw new SqlJobException($"fail at {source}", ex);
        }
    }

    private void ValidateSqlStep(SqlStep step, IReadOnlyDictionary<string, string> resources)
    {
        try
        {
            ValidateMandatoryString(step.Name, nameof(step.Name));
            ValidateMandatoryString(step.QueryResource, nameof(step.QueryResource));
            if (string.IsNullOrWhiteSpace(step.ConnectionName)) { step.ConnectionName = Properties.DefaultConnectionName; }
            step.ConnectionString = ValidateConnectionName(step.ConnectionName);

            if (!resources.TryGetValue(step.QueryResource ?? string.Empty, out var resource))
            {
                throw new SqlJobException($"step '{step.Name}' query resource '{step.QueryResource}' could not be found");
            }

            step.Script = resource;
        }
        catch (Exception ex)
        {
            var source = nameof(ValidateSqlStep);
            _logger.LogError(ex, "fail at {Source}", source);
            MessageBroker.AppendLog(LogLevel.Error, $"fail at {source}. {ex.Message}");
            throw new SqlJobException($"fail at {source}", ex);
        }
    }
}