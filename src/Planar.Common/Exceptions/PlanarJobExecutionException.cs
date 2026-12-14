using System;

namespace Planar.Common.Exceptions;

public class PlanarJobExecutionException(string message) : Exception(message)
{
    public string? ExceptionText { get; set; }

    public string? MostInnerMessage { get; set; }

    public string? MostInnerExceptionText { get; set; }
}