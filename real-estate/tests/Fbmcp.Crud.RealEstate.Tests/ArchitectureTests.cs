// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Api;
using Fbmcp.Crud.RealEstate.Data;

namespace Fbmcp.Crud.RealEstate.Tests;

/// <summary>
/// The layers hold: routes only pass on to use cases, use cases know nothing of HTTP, and one place decides who may see
/// what. There is no list of exceptions.
/// </summary>
public sealed partial class ArchitectureTests
{
    private static readonly string Repository = Path.GetFullPath(Path.Combine(Here(), "..", "..", ".."));

    [Fact]
    public void The_source_keeps_to_the_layers()
    {
        List<string> files = [.. new[] { "shared", "real-estate/src", "real-estate/messages/src", "hotels/src" }
            .SelectMany(d => Directory.EnumerateFiles(Path.Combine(Repository, d), "*.cs", SearchOption.AllDirectories))
            .Where(f => !Built().IsMatch(f.Replace('\\', '/')))];
        Assert.True(files.Count > 80, $"Only {files.Count} files were found.");

        List<string> wrong = [.. files.SelectMany(f => Wrong(Path.GetRelativePath(Repository, f).Replace('\\', '/'), File.ReadAllText(f)))];

        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
    }

    /// <summary>
    /// The worker's account sees the rows of all owners. Whoever uses it in another place has to add it here, and to say why
    /// it is not a user's request.
    /// </summary>
    [Fact]
    public void Only_these_work_for_all_owners()
    {
        string[] known =
        [
            // Announcements of the booking platforms and of issue trackers, and what other services read or send: each checks a secret or a certificate.
            "monitoring/src/Fbmcp.Crud.Monitoring.Api/BridgeEndpoints.cs",
            "monitoring/src/Fbmcp.Crud.Monitoring.Api/IncidentEndpoints.cs",
            "real-estate/src/Fbmcp.Crud.RealEstate.Api/Channels/ChannelEndpoints.cs",
            "real-estate/src/Fbmcp.Crud.RealEstate.Api/Messages/MessageRelayEndpoints.cs",
            // The count of calls to Channex, which all owners share.
            "real-estate/src/Fbmcp.Crud.RealEstate.Api/Channels/ChannelCalls.cs",
            // Work that runs by itself.
            "monitoring/src/Fbmcp.Crud.Monitoring.Api/Bridges/OutboxWorker.cs",
            "real-estate/messages/src/Fbmcp.Messages/Conversations/Reader.cs",
            "real-estate/messages/src/Fbmcp.Messages/Drafts/DraftWork.cs",
            "real-estate/src/Fbmcp.Crud.RealEstate.Api/Channels/ChannelWorker.cs",
            "real-estate/src/Fbmcp.Crud.RealEstate.Api/Cleanings/TeamWorker.cs",
            // Whoever accepts an invitation has no right yet. The secret of the invitation is checked first.
            "real-estate/src/Fbmcp.Crud.RealEstate.Api/Team/InvitationAcceptance.cs",
            "real-estate/src/Fbmcp.Crud.RealEstate.Api/Reviews/ReviewWork.cs",
            // Nobody's request can change who owns a house together with whom. The invitation, or who asks, is checked first.
            "real-estate/src/Fbmcp.Crud.RealEstate.Api/Team/CoOwnerService.cs",
            "real-estate/src/Fbmcp.Crud.RealEstate.Api/Team/HouseSharing.cs",
        ];

        IEnumerable<string> found = new[] { "shared", "real-estate", "monitoring", "hotels", "schools" }
            .SelectMany(d => Directory.EnumerateFiles(Path.Combine(Repository, d), "*.cs", SearchOption.AllDirectories))
            .Select(f => (Name: Path.GetRelativePath(Repository, f).Replace('\\', '/'), Path: f))
            .Where(f => !Built().IsMatch(f.Name) && !f.Name.Contains("/tests/", StringComparison.Ordinal) && ForAllOwners().IsMatch(File.ReadAllText(f.Path)))
            .Select(f => f.Name);

        Assert.Equal(known.Order(StringComparer.Ordinal), found.Order(StringComparer.Ordinal));
    }

    /// <summary>Each rule finds what it is there for.</summary>
    [Theory]
    [InlineData("real-estate/src/X/Houses/HouseEndpoints.cs", "Get(Guid id, RealEstateDbContext db)")]
    [InlineData("real-estate/src/X/Houses/HouseEndpoints.cs", "using Microsoft.EntityFrameworkCore;")]
    [InlineData("real-estate/messages/src/X/ConversationEndpoints.cs", "Get(string id, CrudClient crud)")]
    [InlineData("real-estate/src/X/Houses/HouseService.cs", "Get(ClaimsPrincipal user)")]
    [InlineData("real-estate/src/X/Houses/HouseService.cs", "return TypedResults.NotFound();")]
    [InlineData("real-estate/messages/src/X/ConversationService.cs", "using Microsoft.AspNetCore.Http;")]
    [InlineData("real-estate/src/X/Houses/HouseService.cs", "db.Houses.FirstOrDefaultAsync(h => h.Id == id)")]
    [InlineData("real-estate/src/X/Reviews/ReviewWork.cs", "db.Houses.Where(h => h.OwnerId == owner)")]
    [InlineData("real-estate/src/X/Reviews/ReviewWork.cs", "db.Houses.Where(h => owner == h.OwnerId)")]
    [InlineData("hotels/src/X/HotelEndpoints.cs", "db.Properties.Where(h => h.OwnerId != user)")]
    [InlineData("real-estate/src/X/Reviews/ReviewWork.cs", "string.Equals(h.OwnerId, owner)")]
    [InlineData("shared/Fbmcp.Crud.Hosting/CrudHost.cs", "h.OwnerId.Equals(owner)")]
    [InlineData("shared/Fbmcp.Crud.Core/Outcome.cs", "using Microsoft.AspNetCore.Http;")]
    public void A_break_of_the_layers_is_found(string file, string code) => Assert.NotEmpty(Wrong(file, code));

    /// <summary>Whoever adds a use case has to say for whom it acts, or name it here because it tells nothing of a user's.</summary>
    [Fact]
    public void A_use_case_acts_for_a_caller()
    {
        string[] ofNobody = ["MessageService.Status"];
        IEnumerable<Type> services = typeof(HouseAccess).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsNested: false } && t.Name.EndsWith("Service", StringComparison.Ordinal));
        MethodInfo[] all = [.. services.SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))];
        Assert.True(all.Length > 40, $"Only {all.Length} use cases were found.");

        Assert.Equal(ofNobody, all.Where(m => m.GetParameters().FirstOrDefault()?.ParameterType != typeof(Caller))
            .Select(m => $"{m.DeclaringType!.Name}.{m.Name}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_record_with_an_owner_is_under_the_owner_rule()
    {
        Type[] owned = [.. typeof(House).Assembly.GetTypes().Where(t => t is { IsClass: true, IsPublic: true } && t.GetProperty("OwnerId") is not null)];

        Assert.Equal([
            "ChannelLeftover", "ChannelOwner", "CoOwner", "EndedOwner", "House", "Invitation", "Person", "PersonMark", "SupportVisit",
            "TeamBooking", "TeamCoOwner", "TeamCode", "TeamHouse", "TeamMember", "TeamPerson", "TeamTask", "TeamTaskNote", "TeamTenancy",
        ], owned.Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.All(owned, t => Assert.True(t.IsAssignableTo(typeof(IOwned)), t.Name));
    }

    private static IEnumerable<string> Wrong(string file, string code)
    {
        bool realEstate = file.StartsWith("real-estate/", StringComparison.Ordinal);
        bool route = file.EndsWith("Endpoints.cs", StringComparison.Ordinal);
        bool web = route || file.EndsWith("/Program.cs", StringComparison.Ordinal) || file.EndsWith("Setup.cs", StringComparison.Ordinal)
            || file.Contains("/Web/", StringComparison.Ordinal);

        if (realEstate && route && Storage().Match(code) is { Success: true } s)
        {
            yield return $"{file}: a route reaches past its use case ({s.Value}).";
        }
        if (((realEstate && !web) || file.StartsWith("shared/Fbmcp.Crud.Core/", StringComparison.Ordinal)) && Web().Match(code) is { Success: true } w)
        {
            yield return $"{file}: only routes know of HTTP ({w.Value}).";
        }
        if (realEstate && file.EndsWith("Service.cs", StringComparison.Ordinal) && AllHouses().IsMatch(code))
        {
            yield return $"{file}: a use case asks HouseAccess for houses, not the database.";
        }
        if (!file.EndsWith("/Ownership.cs", StringComparison.Ordinal) && Owner().Match(code) is { Success: true } o)
        {
            yield return $"{file}: only Ownership compares an owner ({o.Value}).";
        }
    }

    private static string Here([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;

    [GeneratedRegex(@"/(obj|bin|bin\\Debug|Migrations)/")]
    private static partial Regex Built();

    [GeneratedRegex(@"\bCreateWorkerScope\b|\bWorksAcrossUsers\b|\bActAsWorker\b|ConnectionStrings:Worker")]
    private static partial Regex ForAllOwners();

    [GeneratedRegex(@"\w*DbContext\b|EntityFrameworkCore|\bRealEstate\.Data\b|\bMessages\.Data\b|\bChannexClient\b|\bCrudClient\b|\bIHttpClientFactory\b")]
    private static partial Regex Storage();

    [GeneratedRegex(@"Microsoft\.AspNetCore|\bClaimsPrincipal\b|\bHttpContext\b|\bTypedResults\b|(?<![\w.])Results\.")]
    private static partial Regex Web();

    [GeneratedRegex(@"\bdb\.Houses\b(?!\.(Add|OwnedBy)\()")]
    private static partial Regex AllHouses();

    [GeneratedRegex(@"\bOwnerId\s*[!=]=|[!=]=\s*(\w+[!?]?\.)*OwnerId\b|\bOwnerId\.Equals|\bEquals\([^)]*\bOwnerId\b|\bOwnerId\s+is\s+(not\s+)?""|Contains\([^)]*\bOwnerId\b")]
    private static partial Regex Owner();
}
