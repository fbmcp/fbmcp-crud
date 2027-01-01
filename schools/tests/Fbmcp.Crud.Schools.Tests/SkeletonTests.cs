// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Identity;
using Fbmcp.Auth.Tests;
using System.Net;

namespace Fbmcp.Crud.Schools.Tests;

/// <summary>The skeleton starts, migrates, answers its health checks and keeps its API shape private.</summary>
public sealed class SkeletonTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task The_health_checks_answer()
    {
        using HttpClient own = api.CreateClient();
        own.DefaultRequestHeaders.Add(TestCaller.Header, TestCaller.Local);
        Assert.Equal(HttpStatusCode.OK, (await own.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await own.GetAsync("/health/ready")).StatusCode);
    }

    [Fact]
    public async Task The_OpenAPI_document_needs_a_signed_in_user()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().GetAsync("/openapi/crud.json")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.As("skeleton").GetAsync("/openapi/crud.json")).StatusCode);
    }
}
