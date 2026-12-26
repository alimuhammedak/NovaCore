using NovaCore.Abstractions.Identity;

namespace NovaCore.EntityFrameworkCore.Persistence;

/// <summary>The caller of a host that registers no <see cref="ICurrentUser"/>: nobody.</summary>
internal sealed class NoCurrentUser : ICurrentUser
{
    public static readonly NoCurrentUser Instance = new();

    public bool IsAuthenticated => false;

    public string? UserId => null;

    public string? UserName => null;

    public string? Email => null;

    public IReadOnlyCollection<string> Roles => [];

    public IReadOnlyCollection<string> Permissions => [];

    public bool IsInRole(string role) => false;

    public bool HasPermission(string permission) => false;
}
