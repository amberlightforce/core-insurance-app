using CoreIns.SharedKernel;
using Microsoft.Extensions.Hosting;

namespace CoreIns.Modules.Documents.Services;

/// <summary>One document of an envelope as the provider sees it: the id and the content hash it signs.</summary>
internal sealed record SignatureDispatchDocument(Guid DocumentId, string ContentHash);

/// <summary>One signatory of an envelope as the provider sees it (the identifier is masked until a real provider needs the clear value).</summary>
internal sealed record SignatureDispatchSigner(Guid SignerId, string Role, int Order, string MaskedIdentifier);

/// <summary>What the provider is asked to send.</summary>
internal sealed record SignatureDispatch(
    Guid EnvelopeId, string Level, Instant? Deadline, IReadOnlyList<SignatureDispatchDocument> Documents, IReadOnlyList<SignatureDispatchSigner> Signers);

/// <summary>
/// An e-signature provider (BO-DOC-10). Only the stub <c>stub-sign</c> exists: a real provider (QTSP, gov.gr co-signing) is deferred until a
/// vendor is chosen (OI-DOC-05, RK-DOC-04). Providers report progress back through <c>doc.ProviderEvent.receive</c>.
/// </summary>
internal interface ISignatureProvider
{
    /// <summary>The provider code used in the envelope and in <c>/provider-events/{provider}</c>.</summary>
    string Code { get; }

    /// <summary>False when this provider must not be used in the current environment (the stub in Production).</summary>
    bool IsAvailable { get; }

    /// <summary>True when the provider can produce signatures of the level (SIMPLE, ADVANCED, QUALIFIED).</summary>
    bool SupportsLevel(string level);

    /// <summary>Hands the envelope to the provider and returns the provider's own reference.</summary>
    Task<string> SendAsync(SignatureDispatch dispatch, CancellationToken cancellationToken);

    /// <summary>Asks the provider to remind the signatories.</summary>
    Task RemindAsync(string providerRef, IReadOnlyList<Guid> signerIds, CancellationToken cancellationToken);

    /// <summary>Tells the provider that the envelope is cancelled.</summary>
    Task VoidAsync(string providerRef, string reason, CancellationToken cancellationToken);
}

/// <summary>
/// The stub provider: makes up a reference and never calls anything outside the process. Signing is simulated by posting a callback to
/// <c>/api/doc/v1/provider-events/stub-sign</c>. Refused in Production, where no signature provider is available yet (fail closed).
/// </summary>
internal sealed class StubSignatureProvider(IHostEnvironment environment) : ISignatureProvider
{
    public const string ProviderCode = "stub-sign";

    public string Code => ProviderCode;

    public bool IsAvailable => !environment.IsProduction();

    public bool SupportsLevel(string level) => level == "SIMPLE";

    public Task<string> SendAsync(SignatureDispatch dispatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dispatch);
        return Task.FromResult($"{ProviderCode}:{dispatch.EnvelopeId:N}");
    }

    public Task RemindAsync(string providerRef, IReadOnlyList<Guid> signerIds, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task VoidAsync(string providerRef, string reason, CancellationToken cancellationToken) => Task.CompletedTask;
}
