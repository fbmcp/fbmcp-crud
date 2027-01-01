// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Reflection;
using Fbmcp.Crud.Core;
using Fbmcp.Messages.Conversations;
using Fbmcp.Messages.Data;

namespace Fbmcp.Messages.Tests;

public sealed class ArchitectureTests
{
    /// <summary>Whoever adds a use case has to say for whom it acts, or name it here because it tells nothing of a user's.</summary>
    [Fact]
    public void A_use_case_acts_for_a_caller()
    {
        MethodInfo[] all = typeof(ConversationService).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        Assert.Equal(8, all.Length);
        // fbmcp-crud gets the caller's own token with it, and looks through that owner's houses.
        Assert.Equal(["CheckAsync"], all.Where(m => m.GetParameters().FirstOrDefault()?.ParameterType != typeof(Caller)).Select(m => m.Name));
    }

    [Fact]
    public void A_record_with_an_owner_is_under_the_owner_rule() => Assert.True(typeof(Conversation).IsAssignableTo(typeof(IOwned)));
}
