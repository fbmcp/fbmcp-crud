// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth;

namespace Fbmcp.Crud.RealEstate.Api.Web;

/// <summary>Asks fbmcp-a with the token of the request, so it can only ever be about the user who sent it.</summary>
internal sealed class OwnAccount(IHttpContextAccessor http, AuthApiClient auth) : IOwnAccount
{
    private HttpContext Request => http.HttpContext ?? throw new InvalidOperationException("Nobody is signed in outside a request.");

    private string Token => Request.Request.Headers.Authorization.ToString() is var h && h.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
        ? h["Bearer ".Length..].Trim()
        : throw new InvalidOperationException("The request has no token.");

    public Task<string?> EmailAsync(CancellationToken ct) => auth.OwnEmailAsync(Token, ct);

    public async Task BecomeOwnerAsync(CancellationToken ct)
    {
        if (AuthRoles.Strongest(Request.User.FindAll(AuthClaims.Role).Select(c => c.Value)) == AuthRoles.Member)
        {
            await auth.BecomeOwnerAsync(Token, ct);
        }
    }
}
