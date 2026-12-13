// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.Hotels.Data;

/// <summary>
/// The hotels database. It has no tables yet: the entities come with the concrete API.
/// Names will be snake_case, as in the real-estate API.
/// </summary>
public sealed class HotelsDbContext(DbContextOptions<HotelsDbContext> options) : DbContext(options);
