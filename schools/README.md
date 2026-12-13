# Schools API (skeleton)

The host, an empty database context with its first migration, health checks and the OpenAPI document. It has no
endpoints yet. It is built and tested like real estate:

```sh
dotnet test schools/Fbmcp.Crud.Schools.slnx
```

Add entities to `src/Fbmcp.Crud.Schools.Data` and endpoint classes to `src/Fbmcp.Crud.Schools.Api`, mapped in `Program.cs`
on the group that `UseCrudHostingAsync` returns. fbmcp-docker does not run it yet.
