using System.Text;
using PayOps.BankFile.Api.Authentication;
using PayOps.BankFile.Data;
using PayOps.Database.Lookups;

namespace PayOps.BankFile.Api.Endpoints;

public static class BankFileEndpoints
{
    public static IEndpointRouteBuilder MapBankFileEndpoints(this IEndpointRouteBuilder app)
    {
        var runs = app.MapGroup("/api/bank-runs").WithTags("BankRuns");

        runs.MapGet("/", async (
                BatchStatusCode? batchStatus,
                ApprovalStatusCode? approvalStatus,
                int? bankId,
                int page,
                int pageSize,
                BankRunService service,
                CancellationToken ct) =>
            Results.Ok(await service.ListRunsAsync(batchStatus, approvalStatus, bankId, page <= 0 ? 1 : page, pageSize <= 0 ? 25 : pageSize, ct)))
            .RequireAuthorization(BankFileApiAuth.ReadPolicy);

        runs.MapGet("/{id:int}", async (int id, BankRunService service, CancellationToken ct) =>
        {
            var run = await service.GetRunAsync(id, ct);
            return run is null ? Results.NotFound() : Results.Ok(run);
        }).RequireAuthorization(BankFileApiAuth.ReadPolicy);

        runs.MapPost("/draft", async (
            CreateDraftRunRequest? request,
            BankRunService service,
            CurrentStaff staff,
            CancellationToken ct) =>
        {
            if (staff.Identity is null)
                return Results.Unauthorized();

            var result = await service.CreateDraftRunAsync(request ?? new CreateDraftRunRequest(null, null), staff.Identity, ct);
            if (!result.IsSuccess)
                return ToProblem(result.Failure!.Value, result.Error!);
            if (result.Value is null)
                return Results.NoContent();
            return Results.Created($"/api/bank-runs/{result.Value.Run.Id}", result.Value);
        }).RequireAuthorization(BankFileApiAuth.OperatePolicy);

        runs.MapPost("/{id:int}/approve", async (
            int id,
            ApproveRunRequest? request,
            BankRunService service,
            CurrentStaff staff,
            CancellationToken ct) =>
        {
            if (staff.Identity is null)
                return Results.Unauthorized();

            var result = await service.ApproveRunAsync(id, request ?? new ApproveRunRequest(null, null), staff.Identity, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ToProblem(result.Failure!.Value, result.Error!);
        }).RequireAuthorization(BankFileApiAuth.ApprovePolicy);

        runs.MapPost("/{id:int}/reject", async (
            int id,
            RejectRunRequest request,
            BankRunService service,
            CurrentStaff staff,
            CancellationToken ct) =>
        {
            if (staff.Identity is null)
                return Results.Unauthorized();

            var result = await service.RejectRunAsync(id, request, staff.Identity, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ToProblem(result.Failure!.Value, result.Error!);
        }).RequireAuthorization(BankFileApiAuth.ApprovePolicy);

        runs.MapPost("/{id:int}/generate-file", async (
            int id,
            BankRunService service,
            CurrentStaff staff,
            CancellationToken ct) =>
        {
            if (staff.Identity is null)
                return Results.Unauthorized();

            var result = await service.GenerateAndWriteOutgoingFileAsync(id, staff.Identity, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ToProblem(result.Failure!.Value, result.Error!);
        }).RequireAuthorization(BankFileApiAuth.OperatePolicy);

        var files = app.MapGroup("/api/bank-files").WithTags("BankFiles");

        files.MapGet("/{id:long}/download", async (long id, BankRunService service, CancellationToken ct) =>
        {
            var file = await service.DownloadBankFileAsync(id, ct);
            if (file is null)
                return Results.NotFound();

            return Results.File(Encoding.UTF8.GetBytes(file.Content), "text/plain", file.FileName);
        }).RequireAuthorization(BankFileApiAuth.ReadPolicy);

        files.MapPost("/incoming", async (
            IncomingBankFileRequest request,
            IncomingBankFileService service,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.FileName) || string.IsNullOrEmpty(request.Content))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = ["FileName and Content are required."] });

            var response = await service.ProcessIncomingFileAsync(request.FileName, request.Content, ct);
            return Results.Ok(response);
        }).RequireAuthorization(BankFileApiAuth.OperatePolicy);

        var profiles = app.MapGroup("/api/bank-profiles").WithTags("BankProfiles");

        profiles.MapGet("/", async (BankProfileService service, CancellationToken ct) =>
            Results.Ok(await service.ListAsync(ct)))
            .RequireAuthorization(BankFileApiAuth.ReadPolicy);

        profiles.MapPost("/", async (CreateBankProfileRequest request, BankProfileService service, CancellationToken ct) =>
        {
            var result = await service.CreateAsync(request, ct);
            return result.IsSuccess
                ? Results.Created($"/api/bank-profiles/{result.Value!.Id}", result.Value)
                : ToProblem(result.Failure!.Value, result.Error!);
        }).RequireAuthorization(BankFileApiAuth.AdminPolicy);

        profiles.MapPut("/{id:int}", async (int id, UpdateBankProfileRequest request, BankProfileService service, CancellationToken ct) =>
        {
            var result = await service.UpdateAsync(id, request, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ToProblem(result.Failure!.Value, result.Error!);
        }).RequireAuthorization(BankFileApiAuth.AdminPolicy);

        return app;
    }

    private static IResult ToProblem(BankFileFailureKind failure, string detail) => failure switch
    {
        BankFileFailureKind.NotFound => Results.Problem(title: "Not Found", detail: detail, statusCode: StatusCodes.Status404NotFound),
        BankFileFailureKind.Validation => Results.Problem(title: "Validation Failed", detail: detail, statusCode: StatusCodes.Status400BadRequest),
        BankFileFailureKind.Conflict => Results.Problem(title: "Conflict", detail: detail, statusCode: StatusCodes.Status409Conflict),
        BankFileFailureKind.Forbidden => Results.Problem(title: "Forbidden", detail: detail, statusCode: StatusCodes.Status403Forbidden),
        _ => Results.Problem(detail: detail, statusCode: StatusCodes.Status500InternalServerError)
    };
}
