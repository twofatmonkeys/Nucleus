using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace TFM.Nucleus.Data
{
    /// <summary>
    /// Runs a <see cref="RowQuery{T}"/>. The read is described here, where a consumer codes against
    /// it, and built into a query and run by the data layer, which implements this and which a
    /// provider hands out through <c>IDataProvider.RowQueryRunner</c>.
    /// </summary>
    internal interface IRowQueryRunner
    {
        /// <summary>Every row, one at a time as the database returns it.</summary>
        IAsyncEnumerable<ResultRow> StreamAsync<T>(RowQuery<T> rows, CancellationToken cancellationToken) where T : ICoreObject<T>, new();

        /// <summary>One page of rows and how many rows match in all, in one round trip.</summary>
        Task<RowPage> ToPageAsync<T>(RowQuery<T> rows, int skip, int take, CancellationToken cancellationToken) where T : ICoreObject<T>, new();

        /// <summary>How many rows match, counted in the database.</summary>
        Task<long> CountAsync<T>(RowQuery<T> rows, CancellationToken cancellationToken) where T : ICoreObject<T>, new();

        /// <summary>True when a row matches, read as the ID of at most one row.</summary>
        Task<bool> AnyAsync<T>(RowQuery<T> rows, CancellationToken cancellationToken) where T : ICoreObject<T>, new();
    }
}
