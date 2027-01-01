// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Collections.Frozen;
using Fbmcp.Auth;

namespace Fbmcp.Crud.Monitoring.Api;

/// <summary>
/// The permission of each call of <c>/api/v1</c>, by operation id. Handling an incident is the daily work of operators;
/// how incidents are set up, and deleting one, is for admins. A call that is not listed is refused to everyone.
/// </summary>
internal static class Calls
{
    private static readonly string[] Read = ["getIncidentConfig", "getIncidentSummary", "listIncidents", "getIncident"];

    private static readonly string[] Work =
        ["createIncident", "updateIncident", "addIncidentComment", "addIncidentEvidence", "deleteIncidentEvidence", "syncIncident"];

    private static readonly string[] Setup =
        ["updateIncidentConfig", "deleteIncident", "listBridges", "createBridge", "updateBridge", "deleteBridge", "testBridge"];

    public static readonly FrozenDictionary<string, string> ByOperation =
        Read.Select(id => (id, Permission: Permissions.OperationsRead))
            .Concat(Work.Select(id => (id, Permission: Permissions.OperationsManage)))
            .Concat(Setup.Select(id => (id, Permission: Permissions.AlertingManage)))
            .ToFrozenDictionary(x => x.id, x => x.Permission, StringComparer.Ordinal);
}
