using System;

namespace Planar.Service.Exceptions;

public class RestClientCancelException : Exception
{
    public object? Value { get; private set; }

    public RestClientCancelException()
    {
    }

    public RestClientCancelException(object value)
    {
        Value = value;
    }
}