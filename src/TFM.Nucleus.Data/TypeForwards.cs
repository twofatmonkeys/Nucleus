using System.Runtime.CompilerServices;
using TFM.Nucleus.Data;
using TFM.Nucleus.Data.Queries;

// The contract a consumer codes against (the data manager, the query adaptor and its async
// operators, the row read and what it returns) moved from this assembly to
// TFM.Nucleus.Abstractions in December 2026, under the same names and namespaces, so that a
// package built on Nucleus references the contracts without the data layer.
//
// These forwards are what keep a package compiled against the old location loading: the runtime
// follows each one to the type's new home. Never remove one within a major version. The package
// validation baseline fails the pack if one goes missing.
[assembly: TypeForwardedTo(typeof(IObjectDataManager))]
[assembly: TypeForwardedTo(typeof(IObjectDataAdaptor<>))]
[assembly: TypeForwardedTo(typeof(IAsyncQueryProvider))]
[assembly: TypeForwardedTo(typeof(ObjectDataAdaptorQueryableExtensions))]
[assembly: TypeForwardedTo(typeof(RowQuery<>))]
[assembly: TypeForwardedTo(typeof(ResultRow))]
[assembly: TypeForwardedTo(typeof(RowPage))]
[assembly: TypeForwardedTo(typeof(MeasureKind))]
[assembly: TypeForwardedTo(typeof(Measure))]
[assembly: TypeForwardedTo(typeof(ResultColumn))]
