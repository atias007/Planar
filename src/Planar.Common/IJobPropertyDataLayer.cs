using System.Threading;
using System.Threading.Tasks;

namespace Planar.Common;

public interface IJobPropertyDataLayer
{
    Task<(string? Properties, string? GlobalConfigKeys)> GetJobProperty(string jobId);
}

public interface IJobHistoryPersistenceDataLayer
{
    Task PersistJobInstanceData(string instanceId, string log, string? exception, int duration, CancellationToken cancellationToken);
}