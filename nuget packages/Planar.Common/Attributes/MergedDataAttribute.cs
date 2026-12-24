using System;

namespace Planar.Job.Attributes
{
    public abstract class MergedDataAttribute : Attribute
    {
        public bool ReadOnly { get; set; }
    }
}