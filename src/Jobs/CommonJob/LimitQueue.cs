using Microsoft.Extensions.Logging;
using Planar;
using System;
using System.Collections.Concurrent;
using System.Drawing;

namespace CommonJob;

internal class LimitQueue<T>(int limit) : ConcurrentQueue<T>
{
    private readonly int _limit = limit;
    private readonly DateTime _created = DateTime.UtcNow;
    private DateTime _updated = DateTime.UtcNow;

    public DateTime Created => _created;
    public DateTime Updated => _updated;

    public new bool Enqueue(T item)
    {
        if (Count > _limit) { return false; }
        base.Enqueue(item);
        _updated = DateTime.UtcNow;
        return true;
    }
}

internal class LimitQueue(string name) : ConcurrentQueue<string>
{
    private const int maxSize = 2 * 20 * 1024 * 1024; // 20mb
    private readonly DateTime _created = DateTime.UtcNow;
    private DateTime _updated = DateTime.UtcNow;
    private int _size = 0;
    public DateTime Created => _created;
    public DateTime Updated => _updated;
    public bool OverLimit => _size > maxSize;
    private bool _freezeLog = false;

    public new void Enqueue(string item)
    {
        if (_freezeLog) { return; }
        if (item == null) { return; }
        if (OverLimit)
        {
            _freezeLog = true;
            var logEntity = new LogEntity
            {
                Level = LogLevel.Warning,
                Message = $"{name} size exceeded 20mb. additional writes will not be recorded"
            };

            item = logEntity.ToString();
        }

        _size += item.Length;
        base.Enqueue(item);
        _updated = DateTime.UtcNow;
    }
}