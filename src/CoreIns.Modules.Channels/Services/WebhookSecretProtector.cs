using CoreIns.Modules.Channels.Domain;
using CoreIns.Platform.DataProtection;
using SkLegalEntityId = CoreIns.SharedKernel.Identifiers.LegalEntityId;

namespace CoreIns.Modules.Channels.Services;

/// <summary>
/// Encrypts the HMAC signing secret of a webhook subscription at rest (BO-CHN-11): an AES-256-GCM envelope under the legal entity's data key
/// (same <see cref="FieldEncryptor"/> as CLM's P2 free text), bound to the field and the subscription id. The <c>secret</c> column holds
/// <c>enc1:&lt;base64 envelope&gt;</c>; a value without that prefix is a legacy plain-text secret (written before BO-CHN-11) and is still readable.
/// </summary>
internal sealed class WebhookSecretProtector(FieldEncryptor encryptor)
{
    public const string Field = "chn.webhook_subscription.secret";
    internal const string Prefix = "enc1:";

    public static bool IsProtected(string stored) => stored.StartsWith(Prefix, StringComparison.Ordinal);

    public async ValueTask<string> ProtectAsync(SkLegalEntityId legalEntity, Guid subscriptionId, string secret, CancellationToken cancellationToken)
    {
        var envelope = await encryptor.EncryptAsync(new LegalEntityId(legalEntity.Value), Field, secret, subscriptionId.ToString("N"), cancellationToken).ConfigureAwait(false);
        return Prefix + Convert.ToBase64String(envelope);
    }

    /// <summary>The plain secret of <paramref name="row"/>; a legacy plain-text value is returned as it is.</summary>
    public async ValueTask<string> RevealAsync(WebhookSubscriptionRow row, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!IsProtected(row.Secret))
        {
            // TODO(hardening): re-encrypt legacy plain-text secrets with a one-off job; new subscriptions are always encrypted.
            return row.Secret;
        }

        var envelope = Convert.FromBase64String(row.Secret[Prefix.Length..]);
        return await encryptor.DecryptAsync(envelope, Field, row.SubscriptionId.ToString("N"), cancellationToken).ConfigureAwait(false);
    }
}
