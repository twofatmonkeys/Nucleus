using System;

namespace TFM.Nucleus.Data
{
    /// <summary>
    /// Marks an entity whose table the application can run without: one that records what the
    /// application does (an audit, a log), never data it works with. Under a read-only schema, a
    /// missing or out-of-date optional table does not stop the provider from starting: the table
    /// is left out of the schema, with a warning, and the feature that writes it turns itself
    /// off. A writable schema creates and updates it like any other.
    /// </summary>
    /// <remarks>Not inherited: a type derived from an optional one is the application's own data unless it says otherwise.</remarks>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class OptionalTableAttribute : Attribute
    {
    }
}
