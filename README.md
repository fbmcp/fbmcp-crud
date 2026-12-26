# fbmcp-crud

fbmcp-crud holds the CRUD APIs of the fbmcp portals, one solution per vertical. Each is an ASP.NET Core host on
.NET 10 with EF Core and its own PostgreSQL database.

| Folder         | State                                                                                                                                     |
| -------------- | ----------------------------------------------------------------------------------------------------------------------------------------- |
| `real-estate/` | Each user's houses, with their bookings, tenancies, prices, maintenance tasks, money and portfolio figures. Syncs with booking platforms. |
| `monitoring/`  | Opt-in incident management for Monitoring workspaces, with Jira and webhook bridges.                                                      |
| `hotels/`      | Skeleton: host, database context, health checks and OpenAPI. No endpoints yet.                                                            |
| `schools/`     | Skeleton, like hotels.                                                                                                                    |
| `shared/`      | `Fbmcp.Crud.Hosting`: sign-in, CORS, rate limit, health, OpenAPI and validation for all.                                                  |

**In the system:** daph calls the real-estate API for the user's own houses (Home, Houses, Calendar), with the user's
Keycloak token. fbmcp-a checks every token (audience `fbmcp-crud`). fbmcp-crud never calls fbmcp-c. The rest of the
system is in [daph's docs/system.md](../daph/docs/system.md).

## Build, test, run

Each vertical builds on its own. fbmcp-a must be a sibling folder (`FbmcpARoot` overrides the path).

```sh
dotnet test real-estate/Fbmcp.Crud.RealEstate.slnx
dotnet run --project real-estate/src/Fbmcp.Crud.RealEstate.Api
```

- The tests need a local PostgreSQL. They create and drop a throwaway database; `FBMCP_CRUD_TEST_POSTGRES` sets the
  server's connection string.
- `FBMCP_CRUD_UPDATE_OPENAPI=1 dotnet test` rewrites `real-estate/docs/api/real-estate.openapi.json` after an intended
  API change. daph generates its client from it (`npm run api:crud`).
- Put local settings in `appsettings.Local.json` (not committed).
- A new migration: `dotnet ef migrations add <Name> --project real-estate/src/Fbmcp.Crud.RealEstate.Data`.

## Docs

- [docs/architecture.md](docs/architecture.md): the hosts, the request path and the settings.
- [docs/system.md](docs/system.md): where fbmcp-crud fits.
- [real-estate/README.md](real-estate/README.md): the real-estate API and how its figures are counted.
