using CoreIns.Modules.Compliance.Contracts.Api;
using CoreIns.Platform.Audit;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace CoreIns.Modules.Compliance.Obligations;

internal sealed record CreateObligation(ObligationCreateRequest Request) : ICommand<ObligationView>;

internal sealed record UpdateObligation(ObligationUpdateRequest Request) : ICommand<ObligationView>;

internal sealed record CreateControl(ControlCreateRequest Request) : ICommand<ControlView>;

internal sealed record IntakeRegulatoryChange(RegulatoryChangeIntakeRequest Request) : ICommand<RegulatoryChangeView>;

internal sealed record TriageRegulatoryChange(RegulatoryChangeTriageRequest Request) : ICommand<RegulatoryChangeView>;

internal sealed class CreateObligationHandler(ObligationEngine engine) : ICommandHandler<CreateObligation, ObligationView>
{
    public Task<Result<ObligationView>> HandleAsync(CreateObligation command, CancellationToken cancellationToken) => engine.CreateObligationAsync(command.Request, cancellationToken);
}

internal sealed class UpdateObligationHandler(ObligationEngine engine) : ICommandHandler<UpdateObligation, ObligationView>
{
    public Task<Result<ObligationView>> HandleAsync(UpdateObligation command, CancellationToken cancellationToken) => engine.UpdateObligationAsync(command.Request, cancellationToken);
}

internal sealed class CreateControlHandler(ObligationEngine engine) : ICommandHandler<CreateControl, ControlView>
{
    public Task<Result<ControlView>> HandleAsync(CreateControl command, CancellationToken cancellationToken) => engine.CreateControlAsync(command.Request, cancellationToken);
}

internal sealed class IntakeRegulatoryChangeHandler(ObligationEngine engine) : ICommandHandler<IntakeRegulatoryChange, RegulatoryChangeView>
{
    public Task<Result<RegulatoryChangeView>> HandleAsync(IntakeRegulatoryChange command, CancellationToken cancellationToken) => engine.IntakeChangeAsync(command.Request, cancellationToken);
}

internal sealed class TriageRegulatoryChangeHandler(ObligationEngine engine) : ICommandHandler<TriageRegulatoryChange, RegulatoryChangeView>
{
    public Task<Result<RegulatoryChangeView>> HandleAsync(TriageRegulatoryChange command, CancellationToken cancellationToken) => engine.TriageChangeAsync(command.Request, cancellationToken);
}

internal sealed class CreateObligationAuditor : ICommandAuditor<CreateObligation, ObligationView>
{
    public CommandAuditFacts Describe(CreateObligation command, Result<ObligationView>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty.With("obligationCode", command.Request.Code ?? string.Empty), Changes = AuditDiff.Compute(null, new { code = command.Request.Code, status = result is { IsSuccess: true } ok ? ok.Value.Status : null }) };
}

internal sealed class UpdateObligationAuditor : ICommandAuditor<UpdateObligation, ObligationView>
{
    public CommandAuditFacts Describe(UpdateObligation command, Result<ObligationView>? result) =>
        new()
        {
            BusinessKeys = BusinessKeys.Empty.With("obligationCode", command.Request.Code ?? string.Empty),
            Changes = AuditDiff.Compute(null, new { code = command.Request.Code, status = command.Request.Status, reason = command.Request.Reason, version = result is { IsSuccess: true } ok ? ok.Value.RecordVersion : 0 }),
        };
}

internal sealed class CreateControlAuditor : ICommandAuditor<CreateControl, ControlView>
{
    public CommandAuditFacts Describe(CreateControl command, Result<ControlView>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty, Changes = AuditDiff.Compute(null, new { controlId = command.Request.ControlId }) };
}

internal sealed class IntakeRegulatoryChangeAuditor : ICommandAuditor<IntakeRegulatoryChange, RegulatoryChangeView>
{
    public CommandAuditFacts Describe(IntakeRegulatoryChange command, Result<RegulatoryChangeView>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty, Changes = AuditDiff.Compute(null, new { changeId = result is { IsSuccess: true } ok ? ok.Value.ChangeId : null }) };
}

internal sealed class TriageRegulatoryChangeAuditor : ICommandAuditor<TriageRegulatoryChange, RegulatoryChangeView>
{
    public CommandAuditFacts Describe(TriageRegulatoryChange command, Result<RegulatoryChangeView>? result) =>
        new() { BusinessKeys = BusinessKeys.Empty, Changes = AuditDiff.Compute(null, new { changeId = command.Request.ChangeId, decision = command.Request.Decision, status = result is { IsSuccess: true } ok ? ok.Value.Status : null }) };
}

/// <summary>REST facade of the cmp.Obligation, cmp.Control and cmp.RegulatoryChange operations (contracts/openapi/cmp.yaml, BO-CMP-13).</summary>
[ApiController]
#pragma warning disable CA1822 // Not static: ASP.NET does not route static controller methods.
internal sealed class ObligationsController : ControllerBase
{
    [HttpPost("api/cmp/v1/obligations/create")]
    [Authorize(Policy = "cmp.Obligation.create")]
    public async Task<IResult> CreateAsync([FromBody] ObligationCreateRequest request, [FromServices] ICommandHandler<CreateObligation, ObligationView> handler, CancellationToken ct) =>
        (await handler.HandleAsync(new CreateObligation(request), ct).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("api/cmp/v1/obligations/update")]
    [Authorize(Policy = "cmp.Obligation.update")]
    public async Task<IResult> UpdateAsync([FromBody] ObligationUpdateRequest request, [FromServices] ICommandHandler<UpdateObligation, ObligationView> handler, CancellationToken ct) =>
        (await handler.HandleAsync(new UpdateObligation(request), ct).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpGet("api/cmp/v1/obligations/{code}")]
    [Authorize(Policy = "cmp.Obligation.get")]
    public async Task<IResult> GetAsync(string code, [FromServices] ObligationEngine engine, CancellationToken ct) =>
        (await engine.GetObligationAsync(code, ct).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpGet("api/cmp/v1/obligations")]
    [Authorize(Policy = "cmp.Obligation.list")]
    public async Task<IResult> ListAsync([FromServices] ObligationEngine engine, [FromQuery] string? cursor, [FromQuery] int? limit, [FromQuery] string? status, [FromQuery] string? targetId, CancellationToken ct) =>
        (await engine.ListObligationsAsync(cursor, limit, status, targetId, ct).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("api/cmp/v1/controls/create")]
    [Authorize(Policy = "cmp.Control.create")]
    public async Task<IResult> CreateControlAsync([FromBody] ControlCreateRequest request, [FromServices] ICommandHandler<CreateControl, ControlView> handler, CancellationToken ct) =>
        (await handler.HandleAsync(new CreateControl(request), ct).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpGet("api/cmp/v1/controls")]
    [Authorize(Policy = "cmp.Control.list")]
    public async Task<IResult> ListControlsAsync([FromServices] ObligationEngine engine, [FromQuery] string? cursor, [FromQuery] int? limit, CancellationToken ct) =>
        (await engine.ListControlsAsync(cursor, limit, ct).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("api/cmp/v1/regulatory-changes/intake")]
    [Authorize(Policy = "cmp.RegulatoryChange.intake")]
    public async Task<IResult> IntakeAsync([FromBody] RegulatoryChangeIntakeRequest request, [FromServices] ICommandHandler<IntakeRegulatoryChange, RegulatoryChangeView> handler, CancellationToken ct) =>
        (await handler.HandleAsync(new IntakeRegulatoryChange(request), ct).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpPost("api/cmp/v1/regulatory-changes/triage")]
    [Authorize(Policy = "cmp.RegulatoryChange.triage")]
    public async Task<IResult> TriageAsync([FromBody] RegulatoryChangeTriageRequest request, [FromServices] ICommandHandler<TriageRegulatoryChange, RegulatoryChangeView> handler, CancellationToken ct) =>
        (await handler.HandleAsync(new TriageRegulatoryChange(request), ct).ConfigureAwait(false)).ToHttpResult(HttpContext);

    [HttpGet("api/cmp/v1/regulatory-changes")]
    [Authorize(Policy = "cmp.RegulatoryChange.list")]
    public async Task<IResult> ListChangesAsync([FromServices] ObligationEngine engine, [FromQuery] string? cursor, [FromQuery] int? limit, [FromQuery] string? status, CancellationToken ct) =>
        (await engine.ListChangesAsync(cursor, limit, status, ct).ConfigureAwait(false)).ToHttpResult(HttpContext);
}

internal static class ObligationsRegistration
{
    public static IServiceCollection AddObligations(this IServiceCollection services)
    {
        services.AddScoped<ObligationEngine>();
        services.AddCommandAuditor<CreateObligation, ObligationView, CreateObligationAuditor>();
        services.AddCommandAuditor<UpdateObligation, ObligationView, UpdateObligationAuditor>();
        services.AddCommandAuditor<CreateControl, ControlView, CreateControlAuditor>();
        services.AddCommandAuditor<IntakeRegulatoryChange, RegulatoryChangeView, IntakeRegulatoryChangeAuditor>();
        services.AddCommandAuditor<TriageRegulatoryChange, RegulatoryChangeView, TriageRegulatoryChangeAuditor>();
        services.AddCommand<CreateObligation, ObligationView, CreateObligationHandler>(CommandDescriptor.For("cmp.Obligation.create"));
        services.AddCommand<UpdateObligation, ObligationView, UpdateObligationHandler>(CommandDescriptor.For("cmp.Obligation.update"));
        services.AddCommand<CreateControl, ControlView, CreateControlHandler>(CommandDescriptor.For("cmp.Control.create"));
        services.AddCommand<IntakeRegulatoryChange, RegulatoryChangeView, IntakeRegulatoryChangeHandler>(CommandDescriptor.For("cmp.RegulatoryChange.intake"));
        services.AddCommand<TriageRegulatoryChange, RegulatoryChangeView, TriageRegulatoryChangeHandler>(CommandDescriptor.For("cmp.RegulatoryChange.triage"));
        return services;
    }
}
