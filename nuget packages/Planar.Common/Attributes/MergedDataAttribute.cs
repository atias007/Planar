using System;

namespace Planar.Job.Attributes
{
    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
    public class MergedDataAttribute : Attribute, IDataAttribute
    {
        public bool ReadOnly => true;
    }
}