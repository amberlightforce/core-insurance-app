using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;

namespace CoreIns.Modules.Work.Requests;

/// <summary><c>wrk.request</c>: one back-office request (BO-WRK-09) with the activity that tracks its SLA.</summary>
internal sealed class RequestRow
{
    public const string Open = "OPEN";
    public const string InfoRequested = "INFO_REQUESTED";
    public const string Answered = "ANSWERED";
    public const string Withdrawn = "WITHDRAWN";
    public const string Closed = "CLOSED";
    public const string Converted = "CONVERTED";

    public Guid RequestId { get; set; }

    public LegalEntityId LegalEntityId { get; set; }

    public string Number { get; set; } = string.Empty;

    public string RequestType { get; set; } = string.Empty;

    public string RequesterRealm { get; set; } = string.Empty;

    public string RequesterRef { get; set; } = string.Empty;

    public string Channel { get; set; } = string.Empty;

    public string ObjectModule { get; set; } = string.Empty;

    public string ObjectType { get; set; } = string.Empty;

    public string ObjectId { get; set; } = string.Empty;

    public string Subject { get; set; } = string.Empty;

    public string Body { get; set; } = string.Empty;

    public string Status { get; set; } = Open;

    public Guid ActivityId { get; set; }

    public string ActivityNumber { get; set; } = string.Empty;

    public string QueueCode { get; set; } = string.Empty;

    public string SlaPolicy { get; set; } = string.Empty;

    public Instant TargetAt { get; set; }

    public Instant? AnsweredAt { get; set; }

    public Instant? ClosedAt { get; set; }

    /// <summary>CLOSED, WITHDRAWN or REJECTED once the request is final (the <c>RequestClosed</c> value); null while open.</summary>
    public string? FinalStatus { get; set; }

    public string? CloseReason { get; set; }

    public Guid? ComplaintId { get; set; }

    public string? ComplaintNumber { get; set; }

    public string CreatedBy { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }

    public int RecordVersion { get; set; } = 1;
}

/// <summary><c>wrk.request_message</c>: the append-only thread of a request (submission, requests for information, replies).</summary>
internal sealed class RequestMessageRow
{
    public const string Submitted = "SUBMITTED";
    public const string Reply = "REPLY";
    public const string InfoRequest = "INFO_REQUEST";
    public const string InfoProvided = "INFO_PROVIDED";

    public Guid MessageId { get; set; }

    public Guid RequestId { get; set; }

    public string Kind { get; set; } = string.Empty;

    public string Body { get; set; } = string.Empty;

    public string Author { get; set; } = string.Empty;

    public Instant At { get; set; }
}
