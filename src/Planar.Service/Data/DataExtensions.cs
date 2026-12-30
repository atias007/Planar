using AutoMapper;
using Microsoft.EntityFrameworkCore;
using Planar.API.Common.Entities;
using System;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;

namespace Planar.Service.Data;

public static class DataExtensions
{
    public static void RemoveRange<TEntity>(this DbSet<TEntity> entities, Expression<Func<TEntity, bool>> predicate)
    where TEntity : class
    {
        var records = entities.Where(predicate).ToList();
        if (records.Count > 0)
        {
            entities.RemoveRange(records);
        }
    }

    public static IQueryable<TSource> SetPaging<TSource>(this IQueryable<TSource> source, IPagingRequest pagingRequest)
    {
        pagingRequest.SetPagingDefaults();
        var page = pagingRequest.PageNumber.GetValueOrDefault();
        var size = pagingRequest.PageSize.GetValueOrDefault();
        return source
            .Skip((page - 1) * size)
            .Take(size);
    }

    public static async Task<PagingResponse<TDestination>> ProjectToWithPagingAsync<TSource, TDestination>
        (this IQueryable<TSource> source, IMapper mapper, IPagingRequest pagingRequest, CancellationToken cancellationToken = default)
        where TDestination : class
    {
        var pageQuery = source.SetPaging(pagingRequest);
        var data = await mapper.ProjectTo<TDestination>(pageQuery).ToListAsync(cancellationToken);
        var total = await source.CountAsync(cancellationToken);
        return new PagingResponse<TDestination>(pagingRequest, data, total);
    }

    public static async Task<PagingResponse<TSource>> ToPagingListAsync<TSource>(this IQueryable<TSource> source, IPagingRequest pagingRequest, CancellationToken cancellationToken = default)
        where TSource : class
    {
        pagingRequest.SetPagingDefaults();
        var page = pagingRequest.PageNumber.GetValueOrDefault();
        var size = pagingRequest.PageSize.GetValueOrDefault();
        var count = await source.CountAsync(cancellationToken);
        var data = await source
            .Skip((page - 1) * size)
            .Take(size)
            .ToListAsync(cancellationToken);

        return new PagingResponse<TSource>(pagingRequest, data, count);
    }
}