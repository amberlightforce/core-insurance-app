using CoreIns.Modules.Channels.Domain;
using CoreIns.Modules.Channels.Persistence;
using CoreIns.Platform.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CoreIns.Modules.Channels.Services;

/// <summary>
/// Keeps wrong co-view codes. A wrong code makes the command fail, and a failed command rolls its transaction back, so the attempt is
/// written in a new transaction after that rollback (the same way audit records of rejected commands survive).
/// </summary>
internal sealed class CoViewAttemptRecorder(IServiceProvider services) : ITransactionParticipant
{
    private readonly List<CoViewAttemptRow> _pending = [];

    public int Order => 0;

    public void Record(CoViewAttemptRow attempt) => _pending.Add(attempt);

    public Task BeforeCommitAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task AfterCommitAsync(CancellationToken cancellationToken)
    {
        _pending.Clear();
        return Task.CompletedTask;
    }

    public async Task AfterRollbackAsync(DbSession session, CancellationToken cancellationToken)
    {
        if (_pending.Count == 0)
        {
            return;
        }

        var rows = _pending.ToArray();
        _pending.Clear();
        var transaction = await session.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            var db = services.GetRequiredService<ChannelsDbContext>();
            db.CoViewAttempts.AddRange(rows);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
