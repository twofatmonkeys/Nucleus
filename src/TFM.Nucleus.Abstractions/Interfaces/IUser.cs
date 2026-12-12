namespace TFM.Nucleus
{
    /// <summary>
    /// A person who uses the application, as the application's own sign-in knows them. Nucleus
    /// defines the shape so that a library built on it (per-user settings, an audit trail) can
    /// say who without knowing how the application signs anyone in.
    /// </summary>
    public interface IUser
    {
        /// <summary>The user's identity. It never changes for a user and is never reused.</summary>
        Guid ID { get; }

        /// <summary>The user principal name the user signs in with, such as <c>brenda@example.org</c>.</summary>
        string Upn { get; }

        string? FirstName { get; }

        string? LastName { get; }

        /// <summary>The name to show for the user. Never empty: an application with no better name gives the <see cref="Upn"/>.</summary>
        string DisplayName { get; }
    }

    /// <summary>
    /// Who is signed in, and how to find a user by ID. The application registers one
    /// implementation over its own sign-in; Nucleus ships none, because it knows nothing of how
    /// an application authenticates.
    /// </summary>
    public interface IUserProvider
    {
        /// <summary>The signed-in user, or null when nobody is signed in. Never starts a sign-in.</summary>
        IUser? Get();

        /// <summary>
        /// The signed-in user. When nobody is signed in the application's sign-in is started: where
        /// it completes before this returns (a desktop prompt, say) the user is returned, and where
        /// it cannot (a web request, whose challenge is a redirect that ends the request) a
        /// <see cref="UserRequiredException"/> is thrown once the challenge has begun, so the
        /// caller stops and the user arrives with the next request.
        /// </summary>
        /// <exception cref="UserRequiredException">Nobody is signed in and the sign-in could not complete here.</exception>
        Task<IUser> GetRequiredAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// The user with that ID, signed in or not, or null when there is none or when the
        /// application has no directory to look one up in.
        /// </summary>
        Task<IUser?> GetAsync(Guid id, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// A signed-in user was required and there is none. Thrown by
    /// <see cref="IUserProvider.GetRequiredAsync"/> after the application's sign-in has been
    /// started, where it could not finish before the call returned.
    /// </summary>
    public class UserRequiredException : NucleusException
    {
        public UserRequiredException()
            : this("A signed-in user is required and nobody is signed in.")
        {
        }

        public UserRequiredException(string message, Exception? innerException = null)
            : base(message, innerException)
        {
        }
    }
}
