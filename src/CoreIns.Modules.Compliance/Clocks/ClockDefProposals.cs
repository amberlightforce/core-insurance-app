using CoreIns.Modules.Compliance.Contracts;
using CoreIns.Modules.Compliance.Contracts.Api;
using CoreIns.Modules.Compliance.Persistence;
using CoreIns.Platform.Commands;
using CoreIns.Platform.Context;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace CoreIns.Modules.Compliance.Clocks;

/// <summary>Proposal states (BO-CMP-05): PROPOSED is inactive; APPROVED is the active definition; a later approval supersedes the earlier one.</summary>
internal static class ClockDefProposalStatuses
{
    public const string Proposed = "PROPOSED";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
    public const string Superseded = "SUPERSEDED";
}

/// <summary>
/// A maker-checker proposal for a clock definition that is not seeded (cmp.clock_def_proposal). Only an APPROVED row defines a clock;
/// without one the clock code is unknown and starting it fails closed (OI-CMP-06: CMP_COMPLAINT_ACK is not defined until legal confirms).
/// </summary>
internal sealed class ClockDefProposalRow
{
    public Guid ProposalId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string Code { get; set; } = string.Empty;

    public string Jurisdiction { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Kind { get; set; } = string.Empty;

    public string Duration { get; set; } = string.Empty;

    public string LegalStatus { get; set; } = string.Empty;

    public string Source { get; set; } = string.Empty;

    public string? WarnBefore { get; set; }

    public string? Note { get; set; }

    public string Status { get; set; } = ClockDefProposalStatuses.Proposed;

    public string ProposedBy { get; set; } = string.Empty;

    public Instant ProposedAt { get; set; }

    public string? DecidedBy { get; set; }

    public Instant? DecidedAt { get; set; }

    public string? DecisionComment { get; set; }
}

internal static class ClockDefProposalMapping
{
    public static void MapClockDefProposals(this ModelBuilder modelBuilder) =>
        modelBuilder.Entity<ClockDefProposalRow>(entity =>
        {
            entity.ToTable("clock_def_proposal", table =>
            {
                table.HasCheckConstraint("ck_clock_def_proposal_status", "status IN ('PROPOSED','APPROVED','REJECTED','SUPERSEDED')");
                table.HasCheckConstraint("ck_clock_def_proposal_kind", "kind IN ('WAITING_PERIOD','DEADLINE')");
            });
            entity.HasKey(e => e.ProposalId).HasName("pk_clock_def_proposal");
            entity.Property(e => e.ProposalId).HasColumnName("proposal_id");
            entity.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id");
            entity.Property(e => e.Code).HasColumnName("code");
            entity.Property(e => e.Jurisdiction).HasColumnName("jurisdiction").HasColumnType("char(2)");
            entity.Property(e => e.Name).HasColumnName("name");
            entity.Property(e => e.Kind).HasColumnName("kind");
            entity.Property(e => e.Duration).HasColumnName("duration");
            entity.Property(e => e.LegalStatus).HasColumnName("legal_status");
            entity.Property(e => e.Source).HasColumnName("source");
            entity.Property(e => e.WarnBefore).HasColumnName("warn_before");
            entity.Property(e => e.Note).HasColumnName("note");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.ProposedBy).HasColumnName("proposed_by");
            entity.Property(e => e.ProposedAt).HasColumnName("proposed_at").HasColumnType("timestamptz");
            entity.Property(e => e.DecidedBy).HasColumnName("decided_by");
            entity.Property(e => e.DecidedAt).HasColumnName("decided_at").HasColumnType("timestamptz");
            entity.Property(e => e.DecisionComment).HasColumnName("decision_comment");
            entity.HasIndex(e => new { e.LegalEntityId, e.Code, e.Jurisdiction, e.Status }).HasDatabaseName("ix_clock_def_proposal_lookup");
        });
}

internal static class ClockDefProposalSupport
{
    /// <summary>Codes that may be proposed: the ones the seed list deliberately leaves undefined until legal confirms.</summary>
    public static readonly IReadOnlySet<string> Proposable = new HashSet<string>(StringComparer.Ordinal) { ClockDefinitions.ComplaintAck };

    public static ClockDefinition ToDefinition(ClockDefProposalRow r) => new(
        r.Code, r.Name, r.Kind == "WAITING_PERIOD" ? StatutoryClockKind.WaitingPeriod : StatutoryClockKind.Deadline, r.Duration, r.Jurisdiction, r.LegalStatus,
        r.Source, WarnBefore: r.WarnBefore);

    /// <summary>True when the value is not legally settled: Production refuses to start a clock on it (D-REG-04).</summary>
    public static bool FailClosedInProduction(ClockDefinition d) => d.LegalStatus is ClockLegalStatus.Unverified or ClockLegalStatus.Illustrative;

    public static ClockDefProposalView View(ClockDefProposalRow r) => new()
    {
        ProposalId = r.ProposalId,
        Code = ClockCode.Parse(r.Code),
        Jurisdiction = r.Jurisdiction,
        Name = r.Name,
        Kind = r.Kind == "WAITING_PERIOD" ? ClockDefProposalView.KindValue.WaitingPeriod : ClockDefProposalView.KindValue.Deadline,
        Duration = r.Duration,
        LegalStatus = r.LegalStatus,
        Source = r.Source,
        WarnBefore = r.WarnBefore,
        Note = r.Note,
        Status = Enum.Parse<ClockDefProposalView.StatusValue>(r.Status, ignoreCase: true),
        ProposedBy = r.ProposedBy,
        ProposedAt = r.ProposedAt,
        DecidedBy = r.DecidedBy,
        DecidedAt = r.DecidedAt,
        DecisionComment = r.DecisionComment,
    };
}

internal sealed record ProposeClockDef(ClockDefProposeRequest Request) : ICommand<ClockDefProposeResponse>;

internal sealed record DecideClockDef(ClockDefDecideRequest Request) : ICommand<ClockDefDecideResponse>;

internal sealed class ProposeClockDefValidator : AbstractValidator<ProposeClockDef>
{
    public ProposeClockDefValidator()
    {
        RuleFor(c => c.Request.Code.Value).Must(ClockDefProposalSupport.Proposable.Contains)
            .WithMessage("Only a clock code that is not seeded can be proposed: " + string.Join(", ", ClockDefProposalSupport.Proposable) + ".");
        RuleFor(c => c.Request.Duration).Must(d => IsoPeriod.TryParse(d, out var p) && (p.Years + p.Months + p.Days) > 0)
            .WithMessage("duration must be a positive ISO 8601 period such as P7D.");
        RuleFor(c => c.Request.WarnBefore).Must(w => w is null || IsoPeriod.TryParse(w, out _)).WithMessage("warnBefore must be an ISO 8601 period.");
        RuleFor(c => c.Request.Source).NotEmpty().MaximumLength(500);
        RuleFor(c => c.Request.Jurisdiction).Matches("^[A-Z]{2}$");
    }
}

internal sealed class DecideClockDefValidator : AbstractValidator<DecideClockDef>
{
    public DecideClockDefValidator() => RuleFor(c => c.Request.Comment).MaximumLength(1000);
}

internal sealed class ProposeClockDefHandler(ComplianceDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, ClockEngine engine)
    : ICommandHandler<ProposeClockDef, ClockDefProposeResponse>
{
    public async Task<Result<ClockDefProposeResponse>> HandleAsync(ProposeClockDef command, CancellationToken cancellationToken)
    {
        var r = command.Request;
        var legalEntity = ClockLookup.LegalEntity(context, legalEntities);
        var code = r.Code.Value;
        var open = await db.Set<ClockDefProposalRow>().AnyAsync(
            p => p.LegalEntityId == legalEntity && p.Code == code && p.Jurisdiction == r.Jurisdiction && p.Status == ClockDefProposalStatuses.Proposed, cancellationToken).ConfigureAwait(false);
        if (open)
        {
            return DomainError.Of(ModuleCode.CMP, "PROPOSAL-OPEN", $"A proposal for {code} in {r.Jurisdiction} is already waiting for a decision.");
        }

        var row = new ClockDefProposalRow
        {
            ProposalId = Guid.NewGuid(),
            LegalEntityId = legalEntity,
            Code = code,
            Jurisdiction = r.Jurisdiction,
            Name = string.IsNullOrWhiteSpace(r.Name) ? code : r.Name,
            Kind = r.Kind == ClockDefProposeRequest.KindValue.WaitingPeriod ? "WAITING_PERIOD" : "DEADLINE",
            Duration = r.Duration,
            LegalStatus = r.LegalStatus switch
            {
                ClockDefProposeRequest.LegalStatusValue.Verified => ClockLegalStatus.Verified,
                ClockDefProposeRequest.LegalStatusValue.SecondarySource => ClockLegalStatus.SecondarySource,
                ClockDefProposeRequest.LegalStatusValue.Illustrative => ClockLegalStatus.Illustrative,
                _ => ClockLegalStatus.Unverified,
            },
            Source = r.Source,
            WarnBefore = r.WarnBefore,
            Note = r.Note,
            ProposedBy = context.Actor.ToString(),
            ProposedAt = engine.Now,
        };
        db.Add(row);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new ClockDefProposeResponse { Proposal = ClockDefProposalSupport.View(row) };
    }
}

internal sealed class DecideClockDefHandler(ComplianceDbContext db, RequestContext context, ILegalEntityDirectory legalEntities, ClockEngine engine)
    : ICommandHandler<DecideClockDef, ClockDefDecideResponse>
{
    public async Task<Result<ClockDefDecideResponse>> HandleAsync(DecideClockDef command, CancellationToken cancellationToken)
    {
        var r = command.Request;
        var legalEntity = ClockLookup.LegalEntity(context, legalEntities);
        var row = await db.Set<ClockDefProposalRow>().SingleOrDefaultAsync(p => p.ProposalId == r.ProposalId && p.LegalEntityId == legalEntity, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return DomainError.Of(ModuleCode.CMP, "NOT-FOUND", "The proposal does not exist in your legal entity.");
        }

        if (row.Status != ClockDefProposalStatuses.Proposed)
        {
            return DomainError.Of(ModuleCode.CMP, "PROPOSAL-STATE", "Only a proposal that is waiting for a decision can be decided.");
        }

        // Maker is not checker. TODO(hardening): bind to plt.Approval and an authority type (as CMP.SUBMISSION) instead of this actor comparison.
        var actors = context.OnBehalfOf is { } principal ? new[] { context.Actor.ToString(), principal.ToString() } : [context.Actor.ToString()];
        if (actors.Contains(row.ProposedBy, StringComparer.Ordinal))
        {
            return DomainError.Of(ModuleCode.CMP, "APPROVAL-SAME-USER", "The person who proposed a clock definition cannot decide it (maker is not checker).");
        }

        if (r.Decision == ClockDefDecideRequest.DecisionValue.Approve)
        {
            // One active definition per entity, code and jurisdiction: the earlier approval is superseded.
            var earlier = await db.Set<ClockDefProposalRow>()
                .Where(p => p.LegalEntityId == legalEntity && p.Code == row.Code && p.Jurisdiction == row.Jurisdiction && p.Status == ClockDefProposalStatuses.Approved)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var e in earlier)
            {
                e.Status = ClockDefProposalStatuses.Superseded;
            }

            row.Status = ClockDefProposalStatuses.Approved;
        }
        else
        {
            row.Status = ClockDefProposalStatuses.Rejected;
        }

        row.DecidedBy = context.Actor.ToString();
        row.DecidedAt = engine.Now;
        row.DecisionComment = r.Comment;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new ClockDefDecideResponse { Proposal = ClockDefProposalSupport.View(row) };
    }
}
