// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;

namespace Fbmcp.Crud.Monitoring.Api;

/// <summary>What the two accounts of the database may do. Incidents belong to the whole team, so no row has an owner.</summary>
internal static class DatabaseRules
{
    public static RowRules All { get; } = new RowRules()
        .Common("incidents", Rights.All, Rights.Read | Rights.Add | Rights.Change)
        .Common("incident_evidence", Rights.All, Rights.Read | Rights.Add)
        .Common("incident_timeline", Rights.All, Rights.Read | Rights.Add)
        .Common("incident_settings", Rights.All, Rights.Read)
        .Common("bridges", Rights.All, Rights.Read | Rights.Change)
        .Common("external_links", Rights.All)
        .Common("sync_outbox", Rights.All);
}
