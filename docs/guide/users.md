# Users

Nucleus does not sign anyone in. It defines what a user is and how to ask who is signed in, so
that a library built on Nucleus (settings kept per user, an audit trail) can say *who* without
knowing how the application authenticates.

These types are in `TFM.Nucleus.Abstractions`, namespace `TFM.Nucleus`.

| Type | What it is |
|---|---|
| `IUser` | A user: `ID` (a `Guid` that never changes and is never reused), `Upn`, `FirstName`, `LastName` and `DisplayName` (never empty), and the client the signed-in user is using, `IpAddress` and `UserAgent`, null by default. |
| `IUserProvider` | Who is signed in, and any user by ID. The application registers one implementation, and must: see below. |
| `UserRequiredException` | A signed-in user was required and there is none. A `NucleusException`. |
| `UserProviderNotRegisteredException` | The application registered no `IUserProvider`, so the data manager refuses to start. A `NucleusException`. |

## The provider

The application implements `IUserProvider` over its own sign-in and registers it. Nucleus ships
no implementation.

**It is required.** Resolving the `IObjectDataManager` that `AddNucleusData()` registers throws
`UserProviderNotRegisteredException` when no `IUserProvider` is registered, because nothing
Nucleus records could then say who made a change. Resolving it is usually the first thing a host
does at startup, so the application refuses to start. The check looks for the registration without
resolving it, so a provider registered after `AddNucleusData()`, or one registered as scoped, counts,
though the object log cannot use a scoped one (see below).
It applies whether or not the [object log](object-log.md) is on. An application with nobody to name,
such as a background service or a tool, starts without one by saying so:

<!-- sample: bypass-user-registration -->
```csharp
// A background service with nobody to name: start without an IUserProvider.
// Its object log entries are written without a user.
services.AddNucleus(options =>
{
    options.ReadOnlySchema = false;
    options.BypassUserRegistration = true;
});
```

A manager built by hand, and the stacks of `TFM.Nucleus.Testing`, are not checked.

<!-- sample: user-provider -->
```csharp
// What the application registers: its own sign-in, behind the contract a library asks.
// A web application fills IpAddress and UserAgent from the current request; they default to null.
public sealed record SanctuaryUser(Guid ID, string Upn, string? FirstName, string? LastName, string DisplayName,
    string? IpAddress = null, string? UserAgent = null) : IUser;

public sealed class SanctuaryUsers : IUserProvider
{
    private readonly Dictionary<Guid, SanctuaryUser> _staff = [];

    public SanctuaryUser? SignedIn { get; set; }

    public void Hire(SanctuaryUser user) => _staff[user.ID] = user;

    public IUser? Get() => SignedIn;

    // A web application starts its challenge here before it throws; this one has no sign-in to start.
    public Task<IUser> GetRequiredAsync(CancellationToken cancellationToken = default) =>
        SignedIn is { } user ? Task.FromResult<IUser>(user) : throw new UserRequiredException();

    public Task<IUser?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult<IUser?>(_staff.GetValueOrDefault(id));
}
```

| Member | Answers |
|---|---|
| `Get()` | The signed-in user, or null. It never starts a sign-in, so it is safe anywhere, including code that also runs for anonymous visitors. |
| `GetRequiredAsync(ct)` | The signed-in user. With nobody signed in it starts the application's sign-in. |
| `GetAsync(id, ct)` | The user with that ID, signed in or not. Null when there is none, or when the application has no directory to look in. |

`GetRequiredAsync` cannot always return a user after it has started a sign-in. A desktop
application that prompts can; a web request cannot, because its challenge is a redirect that ends
the request, and the user only exists on the next one. There the provider starts the challenge
and throws `UserRequiredException`. Let it propagate: the response is already the redirect.

`IpAddress` and `UserAgent` describe the client the signed-in user is using now: in a web
application, the current request's remote address and `User-Agent` header. They belong to the user
`Get()` and `GetRequiredAsync` return. A user `GetAsync` looks up by ID is not connected to
anything, and has neither. Both default to null, so an implementation without them still compiles.
The object log keeps the signed-in user's `IpAddress` on each entry, a personal detail an
application must allow for in what it keeps; it does not keep the `UserAgent`.

Register the provider as a singleton, reading the request through `IHttpContextAccessor` in a web
application: a singleton such as the [object log](object-log.md#who-made-the-change) cannot reach a
scoped registration.

## Using it

<!-- sample: user-provider-use -->
```csharp
var visitor = users.Get();                               // null when nobody is signed in; never starts a sign-in
var greeting = $"Hello, {visitor?.DisplayName ?? "stranger"}";

var keeper = await users.GetRequiredAsync(ct);           // signed in, or UserRequiredException
var author = await users.GetAsync(weighedBy, ct);        // anyone by ID, or null
var line = $"{keeper.DisplayName} read a weigh-in by {author?.DisplayName ?? "someone who has left"}";
```

Store a user as their `ID`, never as a name or a UPN: both change. Read the name back through
`GetAsync` when it is shown, and expect null for a user who has since been removed. The object
log also keeps the `DisplayName` an entry was written under, beside the `ID`, because a history
must still say who made a change after they have left.
