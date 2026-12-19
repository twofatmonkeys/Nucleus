using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace TFM.Nucleus.Data
{
    /// <summary>
    /// The async operators a Nucleus query runs in the database rather than over every matching
    /// row. <c>ObjectDataAdaptorQueryableExtensions</c> has no entity constraint on its element
    /// type, so it reaches the adaptor through this interface, which has none either. The data
    /// layer's adaptor implements it; the extensions live beside the contract, so they see only
    /// this.
    /// </summary>
    internal interface INucleusQueryOperators<T>
    {
        /// <summary>
        /// Every row of the query with its child and included queries, in one round trip. A list
        /// holds every row anyway, so it is read as one batch rather than streamed, which sends
        /// each child and included query as a command of its own.
        /// </summary>
        Task<List<T>> ListCoreAsync(CancellationToken cancellationToken);

        /// <summary>One page of the query's rows plus the unpaged total count, in one round trip.</summary>
        Task<PagedResult<T>> PagedCoreAsync(int skip, int take, CancellationToken cancellationToken);

        /// <summary>The first row, read as one row, or the default when there is none.</summary>
        Task<(bool Found, T? Row)> FirstCoreAsync(CancellationToken cancellationToken);

        /// <summary>
        /// The only row, read as at most two rows: the default when there is none, and an
        /// <see cref="System.InvalidOperationException"/> when there are several.
        /// </summary>
        Task<(bool Found, T? Row)> SingleCoreAsync(CancellationToken cancellationToken);

        /// <summary>True when a row matches, read as one ID.</summary>
        Task<bool> AnyCoreAsync(CancellationToken cancellationToken);

        /// <summary>How many rows match, counted in the database.</summary>
        Task<long> CountCoreAsync(CancellationToken cancellationToken);
    }
}
