using Microsoft.AspNetCore.Http.HttpResults;
using OneLoaf.CoreApi.Application.Admin;
using OneLoaf.ServiceDefaults.Security;
using OneLoaf.ServiceDefaults.Validation;

namespace OneLoaf.CoreApi.Endpoints;

/// <summary>Administration panel (<c>/admin</c>): overview, accounts and the content of the library. Administrators only.</summary>
public static class AdminEndpoints
{
    /// <summary>Maps the endpoints.</summary>
    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup(LibraryEndpoints.AdminRoute).WithTags(ApiTags.Administration).RequireAuthorization(Policies.Admin)
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden);

        admin.MapGet("/overview", async (AdminService s, CancellationToken ct) => TypedResults.Ok(await s.GetOverviewAsync(ct)))
            .WithName("GetAdminOverview").WithSummary("Counters of the application")
            .WithDescription("Accounts, new accounts of the last seven days, blocked accounts, recipes, publications, batches and open reports.");

        admin.MapGet("/users", async ([AsParameters] AdminListQuery query, AdminService s, CancellationToken ct) =>
                TypedResults.Ok(await s.ListUsersAsync(query, ct)))
            .WithValidation<AdminListQuery>()
            .WithName("ListUsers").WithSummary("Accounts").WithDescription("Newest first; search looks in the e-mail and the name. Deleted accounts are left out.");
        admin.MapPost("/users/{id:guid}/block", BlockAsync)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("BlockUser").WithSummary("Block an account")
            .WithDescription("The account cannot sign in and its sessions end; an access token already issued works until it expires. " +
                             "409 for the own account and for the last administrator.");
        admin.MapPost("/users/{id:guid}/unblock", UnblockAsync)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("UnblockUser").WithSummary("Unblock an account").WithDescription("The account may sign in again.");
        admin.MapPut("/users/{id:guid}/role", SetRoleAsync).WithValidation<SetUserRoleRequest>()
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("SetUserRole").WithSummary("Change the role of an account")
            .WithDescription("user or admin; the new role applies from the next sign-in or token refresh. 409 for the own account and for the last administrator.");
        admin.MapDelete("/users/{id:guid}", DeleteAsync)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("DeleteUser").WithSummary("Delete an account")
            .WithDescription("Removes the personal data, the sessions and the workspace; publications and comments stay under the name " +
                             "\"Anonymous baker\". 409 for the own account and for the last administrator.");

        admin.MapGet("/publications", async ([AsParameters] AdminListQuery query, AdminService s, CancellationToken ct) =>
                TypedResults.Ok(await s.ListPublicationsAsync(query, ct)))
            .WithValidation<AdminListQuery>()
            .WithName("ListAllPublications").WithSummary("Publications of every status")
            .WithDescription("Newest first; search looks in the title and the name of the author.");
        admin.MapGet("/comments", async ([AsParameters] AdminListQuery query, AdminService s, CancellationToken ct) =>
                TypedResults.Ok(await s.ListCommentsAsync(query, ct)))
            .WithValidation<AdminListQuery>()
            .WithName("ListAllComments").WithSummary("Comments of the library")
            .WithDescription("Visible comments, newest first; search looks in the text and the name of the author.");
        admin.MapDelete("/comments/{id:guid}", RemoveCommentAsync)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("RemoveAnyComment").WithSummary("Hide a comment").WithDescription("The comment disappears from the library.");
        return app;
    }

    private static async Task<NoContent> BlockAsync(Guid id, AdminService admin, CancellationToken ct)
    {
        await admin.BlockAsync(id, ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> UnblockAsync(Guid id, AdminService admin, CancellationToken ct)
    {
        await admin.UnblockAsync(id, ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> SetRoleAsync(Guid id, SetUserRoleRequest request, AdminService admin, CancellationToken ct)
    {
        await admin.SetRoleAsync(id, request, ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> DeleteAsync(Guid id, AdminService admin, CancellationToken ct)
    {
        await admin.DeleteAsync(id, ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> RemoveCommentAsync(Guid id, AdminService admin, CancellationToken ct)
    {
        await admin.RemoveCommentAsync(id, ct);
        return TypedResults.NoContent();
    }
}
