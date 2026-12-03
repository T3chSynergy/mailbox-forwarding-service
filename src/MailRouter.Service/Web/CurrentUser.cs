using MailRouter.Infrastructure.Application;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Options;

namespace MailRouter.Service.Web;

/// <summary>Rechte der angemeldeten Person, einmal je Sitzung (Blazor-Circuit) ermittelt.</summary>
internal sealed class CurrentUser(AuthenticationStateProvider authenticationStateProvider, AccessService accessService, IOptions<WebOptions> webOptions)
{
    private UserAccess? _access;

    public async Task<UserAccess> GetAsync(CancellationToken cancellationToken = default)
    {
        if (_access is null)
        {
            var state = await authenticationStateProvider.GetAuthenticationStateAsync().ConfigureAwait(false);
            _access = await accessService.GetAccessAsync(state.User, webOptions.Value.AdminGroups, cancellationToken).ConfigureAwait(false);
        }

        return _access;
    }
}
