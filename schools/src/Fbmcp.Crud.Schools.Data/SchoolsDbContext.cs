// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.Schools.Data;

/// <summary>
/// The schools database. It has no tables yet: the entities come with the concrete API.
/// Names will be snake_case, as in the real-estate API.
/// </summary>
public sealed class SchoolsDbContext(DbContextOptions<SchoolsDbContext> options) : DbContext(options);
