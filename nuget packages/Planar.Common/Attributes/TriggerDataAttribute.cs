using System;

namespace Planar.Job.Attributes
{
    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
    public class TriggerDataAttribute : Attribute, IDataAttribute
    {
        public bool ReadOnly { get; set; }
    }
}