namespace soft_updater_api.Endpoints;

public static class ProjectEndpoints
{
    // Оба маршрута наследуют проверку роли администратора группы /api/admin.
    public static void MapProjects(this RouteGroupBuilder group)
    {
        group.MapGet("/projects", async (string search, GitLabService svc, CancellationToken ct, int page = 1) =>
        {
            search = search.Trim();
            if (search.Length is < 1 or > 100 || page < 1) return Results.BadRequest();

            var projects = await svc.SearchProjectsAsync(search, page, ct);
            return projects is null ? Results.StatusCode(502) : Results.Ok(projects);
        });

        group.MapGet("/projects/{projectId:int}", async (int projectId, GitLabService svc, CancellationToken ct) =>
        {
            if (projectId <= 0) return Results.BadRequest();
            var project = await svc.GetProjectAsync(projectId, ct);
            return project is null ? Results.NotFound() : Results.Ok(project);
        });
    }
}
