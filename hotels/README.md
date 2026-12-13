# Hotels API (skeleton)

The host, an empty database context with its first migration, health checks and the OpenAPI document. It has no
endpoints yet. It is built and tested like real estate:

```sh
dotnet test hotels/Fbmcp.Crud.Hotels.slnx
```

Add entities to `src/Fbmcp.Crud.Hotels.Data` and endpoint classes to `src/Fbmcp.Crud.Hotels.Api`, mapped in `Program.cs`
on the group that `UseCrudHostingAsync` returns. fbmcp-docker does not run it yet.
