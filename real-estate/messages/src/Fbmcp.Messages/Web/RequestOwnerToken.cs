// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth;

namespace Fbmcp.Messages.Web;

/// <summary>The token that came with the request being answered.</summary>
internal sealed class RequestOwnerToken(IHttpContextAccessor accessor) : IOwnerToken
{
    public string Value => accessor.HttpContext is { } context && AuthTokens.Bearer(context.Request) is { } token
        ? token
        : throw new InvalidOperationException("Nobody is signed in.");
}
