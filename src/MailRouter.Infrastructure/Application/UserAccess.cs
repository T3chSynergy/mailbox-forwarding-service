using System.Security.Claims;
using MailRouter.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MailRouter.Infrastructure.Application;

/// <summary>Was eine angemeldete Person darf: Administration und Rolle je Bereich.</summary>
public sealed class UserAccess
{
    public static readonly UserAccess None = new(string.Empty, false, new Dictionary<int, DepartmentRole>());

    public UserAccess(string userName, bool isAdmin, IReadOnlyDictionary<int, DepartmentRole> departmentRoles)
    {
        UserName = userName;
        IsAdmin = isAdmin;
        DepartmentRoles = departmentRoles;
    }

    public string UserName { get; }

    public bool IsAdmin { get; }

    /// <summary>Höchste Rolle je Bereich.</summary>
    public IReadOnlyDictionary<int, DepartmentRole> DepartmentRoles { get; }

    public bool HasAnyAccess => IsAdmin || DepartmentRoles.Count > 0;

    public bool CanRead(int departmentId) => IsAdmin || DepartmentRoles.ContainsKey(departmentId);

    public bool CanManageRules(int departmentId) =>
        IsAdmin || (DepartmentRoles.TryGetValue(departmentId, out var role) && role >= DepartmentRole.RuleManager);

    /// <summary>Bereiche, deren Daten die Person sehen darf; <c>null</c> = alle (Administration).</summary>
    public IReadOnlyCollection<int>? ReadableDepartments => IsAdmin ? null : [.. DepartmentRoles.Keys];
}

/// <summary>
/// Ermittelt die Rechte aus den AD-Gruppen der angemeldeten Person. Unter Windows-Anmeldung prüft
/// <see cref="ClaimsPrincipal.IsInRole"/> die Gruppenmitgliedschaft (<c>DOMAENE\Gruppe</c>).
/// </summary>
public sealed class AccessService(IDbContextFactory<MailRouterDbContext> dbFactory)
{
    public async Task<UserAccess> GetAccessAsync(ClaimsPrincipal user, IEnumerable<string> adminGroups, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(adminGroups);
        if (user.Identity?.IsAuthenticated != true)
        {
            return UserAccess.None;
        }

        var isAdmin = adminGroups.Any(g => !string.IsNullOrWhiteSpace(g) && user.IsInRole(g));

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var groups = await db.DepartmentGroups.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var roles = new Dictionary<int, DepartmentRole>();
        foreach (var group in groups.Where(g => user.IsInRole(g.GroupName)))
        {
            if (!roles.TryGetValue(group.DepartmentId, out var existing) || group.Role > existing)
            {
                roles[group.DepartmentId] = group.Role;
            }
        }

        return new UserAccess(user.Identity.Name ?? "unbekannt", isAdmin, roles);
    }
}
