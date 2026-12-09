using Microsoft.EntityFrameworkCore;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace Planar.Service.Data;

public interface IBaseDataLayer
{
    DbConnection DbConnection { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default);

    bool IsDuplicateKey(DbUpdateException ex);
}

public abstract class BaseDataLayer(PlanarContext context) : IBaseDataLayer
{
    protected readonly PlanarContext _context = context ?? throw new PlanarJobException(nameof(context));

    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        return await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        return await _context.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    public DbConnection DbConnection => _context.Database.GetDbConnection();

    // 2627 = PK / unique constraint violation, 2601 = unique index violation
    public bool IsDuplicateKey(DbUpdateException ex) => DbFactory.IsDuplicateKey(ex);
}

public abstract class BaseTraceDataLayer(PlanarTraceContext context) : IBaseDataLayer
{
    protected readonly PlanarTraceContext _context = context ?? throw new PlanarJobException(nameof(context));

    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        return await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        return await _context.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    public DbConnection DbConnection => _context.Database.GetDbConnection();

    public bool IsDuplicateKey(DbUpdateException ex) => DbFactory.IsDuplicateKey(ex);
}