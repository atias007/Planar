using System;

namespace Planar.Job.Attributes
{
    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
    public class JobDataAttribute : Attribute, IDataAttribute
    {
        public bool ReadOnly { get; set; }
    }
}