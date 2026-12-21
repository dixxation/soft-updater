using Microsoft.AspNetCore.Antiforgery;

namespace soft_updater_api.Endpoints;

public static class AdminEndpoints
{
    public static IEndpointRouteBuilder MapAdmin(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/admin").RequireAuthorization(AdminAuth.Policy).ExcludeFromDescription();
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            if (!HttpMethods.IsGet(http.Request.Method) &&
                !await http.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(http))
                return Results.StatusCode(403);
            return await next(context);
        });

        group.MapProjects();
        group.MapGet("/packages", (PackageCatalog catalog) => catalog.List());
        group.MapPost("/packages", (PackageEdit edit, PackageCatalog catalog) => Save(null, edit, catalog));
        group.MapPut("/packages/{id}", (string id, PackageEdit edit, PackageCatalog catalog) =>
            Save(id, edit, catalog));
        group.MapDelete("/packages/{id}", (string id, PackageCatalog catalog) =>
            catalog.Delete(id) ? Results.NoContent() : Results.NotFound());

        group.MapGet("/projects/{projectId:int}/releases", async (int projectId, string? asset, GitLabService svc) =>
        {
            if (projectId <= 0 || asset?.Length > 200) return Results.BadRequest();
            return await svc.PreviewAsync(new AppTarget(projectId, asset));
        });

        return routes;
    }

    private static IResult Save(string? id, PackageEdit edit, PackageCatalog catalog)
    {
        if (edit.ProjectId <= 0 || string.IsNullOrWhiteSpace(edit.Name) ||
            edit.Name.Length > 100 || edit.Asset?.Length > 200)
            return Results.BadRequest();

        var saved = catalog.Save(id, edit);
        return saved is { } result ? Results.Ok(new { result.Package, result.Key }) : Results.NotFound();
    }
}
