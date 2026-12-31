// -----------------------------------------------------------------------
// <copyright file="PluginPublication.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;
using Netclaw.AgentPlugins;
using SkillServer.Data;

namespace SkillServer.Services;

internal interface IPluginAutoPublisher
{
    Task<bool> TryPublishAsync(string pluginId, string revision, long expectedGeneration,
        Func<SqliteConnection, SqliteTransaction, CancellationToken, Task<bool>> stillEligible, CancellationToken ct);
}

internal sealed class PublicationConflict(string message) : Exception(message);

internal sealed class PluginPublication(DatabaseInitializer database, PluginProjection projection, UploadScanner scanner,
    IConfiguration configuration) : IPluginAutoPublisher
{
    private readonly Dictionary<string, PluginBinding> _bindings = PluginBinding.Load(configuration);
    internal sealed record Active(long Generation, long? ReleaseId, string? Digest, bool Paused);
    internal sealed record Candidate(string? Version, string Status, string Report, int Policy, byte[] Archive,
        long CheckId, long? SubmitterKeyId, string? ReportedCommit, string? SourceId, string? ResolvedCommit,
        string? SourceReview);
    internal sealed record Member(string OriginalName, string Name, string Digest);
    internal sealed record Owner(string Name, string Publisher);
    internal sealed record Prepared(PluginPreview Preview, IReadOnlyList<ProjectedMember> Members, long? RollbackId);

    private const string Stale = "The release or review changed. Refresh the preview before trying again.";

    internal async Task<RevisionList> ListAsync(string pluginId, CancellationToken ct)
    {
        using var db = new SqliteConnection(database.ConnectionString);
        await db.OpenAsync(ct);
        using var tx = db.BeginTransaction(deferred: true);
        var active = await CurrentAsync(db, tx, pluginId, ct);
        var items = await db.QueryAsync<RevisionSummary>(
            """
            SELECT r.digest AS Digest, r.version AS Version, r.status AS Status, c.submitter_key_id AS SubmitterKeyId,
                   c.reported_commit AS ReportedCommit, c.source_id AS SourceId, c.resolved_commit AS ResolvedCommit,
                   c.checked_at AS CheckedAt
            FROM plugin_revisions r JOIN plugin_checks c ON c.id = (
                SELECT MAX(id) FROM plugin_checks WHERE plugin_id = r.plugin_id AND digest = r.digest)
            WHERE r.plugin_id = @pluginId ORDER BY c.id DESC
            """, new { pluginId, ct }, tx);
        return new RevisionList(pluginId, active.Generation, active.Digest, active.Paused, items.ToArray());
    }

    internal async Task<PublicationEvent[]> HistoryAsync(string pluginId, CancellationToken ct)
    {
        using var db = new SqliteConnection(database.ConnectionString);
        var events = await db.QueryAsync<PublicationEvent>(
            """
            SELECT h.generation AS Generation, h.action AS Action, h.actor AS Actor, h.occurred_at AS OccurredAt,
                   p.digest AS PreviousRevision, r.digest AS ActiveRevision, h.candidate AS Candidate,
                   h.mode AS Mode, h.review AS Review
            FROM plugin_history h LEFT JOIN plugin_releases p ON p.id = h.previous_id
            LEFT JOIN plugin_releases r ON r.id = h.release_id
            WHERE h.plugin_id = @pluginId ORDER BY h.id DESC
            """, new { pluginId, ct });
        return events.ToArray();
    }

    private static async Task<Active> CurrentAsync(SqliteConnection db, SqliteTransaction tx, string pluginId,
        CancellationToken ct) => await db.QuerySingleOrDefaultAsync<Active>(
        """
        SELECT a.generation AS Generation, a.release_id AS ReleaseId, r.digest AS Digest, a.paused AS Paused
        FROM plugin_active a LEFT JOIN plugin_releases r ON a.release_id = r.id WHERE a.plugin_id = @pluginId
        """, new { pluginId, ct }, tx) ?? new Active(0, null, null, false);

    private static async Task<Member[]> MembersAsync(SqliteConnection db, SqliteTransaction tx, long? releaseId,
        CancellationToken ct) => (await db.QueryAsync<Member>(
        """
        SELECT original_name AS OriginalName, name AS Name, digest AS Digest FROM plugin_members
        WHERE release_id = @releaseId ORDER BY original_name
        """, new { releaseId, ct }, tx)).ToArray();

    private static async Task<Dictionary<string, string>> OtherNamesAsync(SqliteConnection db, SqliteTransaction tx,
        string pluginId, CancellationToken ct) => (await db.QueryAsync<Owner>(
        """
        SELECT m.name AS Name, a.plugin_id AS Publisher FROM plugin_members m
        JOIN plugin_active a ON a.release_id = m.release_id WHERE a.plugin_id <> @pluginId
        UNION ALL
        SELECT s.name, 'standalone skill' FROM skills s WHERE EXISTS (
            SELECT 1 FROM skill_versions v WHERE v.skill_id = s.id)
        """, new { pluginId, ct }, tx)).ToDictionary(x => x.Name, x => x.Publisher, StringComparer.OrdinalIgnoreCase);

    internal async Task<PluginPreview> PreviewAsync(string pluginId, PreviewRequest request, CancellationToken ct) =>
        (await PrepareAsync(pluginId, request, ct)).Preview;

    // Rollback selects the previous immutable release, including its aliases, entirely from local storage.
    private async Task<Prepared> PrepareAsync(string pluginId, PreviewRequest? request, CancellationToken ct)
    {
        using var db = new SqliteConnection(database.ConnectionString);
        await db.OpenAsync(ct);
        using var tx = db.BeginTransaction(deferred: true);
        var active = await CurrentAsync(db, tx, pluginId, ct);
        long? rollbackId = null;
        if (request is null)
        {
            rollbackId = await db.QuerySingleOrDefaultAsync<long?>(
                """
                SELECT previous_id FROM plugin_history WHERE plugin_id = @pluginId AND previous_id IS NOT NULL
                    AND previous_id IS NOT @current AND action <> 'decline' ORDER BY id DESC LIMIT 1
                """, new { pluginId, current = active.ReleaseId, ct }, tx)
                ?? throw new PublicationConflict("There is no earlier release to restore.");
        }
        var revision = request?.Revision;
        var candidate = await db.QuerySingleOrDefaultAsync<Candidate>(
            """
            SELECT r.version AS Version, r.status AS Status, r.report AS Report, r.policy AS Policy,
                   r.archive AS Archive, c.source_review AS SourceReview, c.id AS CheckId, c.submitter_key_id AS SubmitterKeyId,
                   c.reported_commit AS ReportedCommit, c.source_id AS SourceId, c.resolved_commit AS ResolvedCommit
            FROM plugin_revisions r JOIN plugin_checks c ON c.plugin_id = r.plugin_id AND c.digest = r.digest
            WHERE r.plugin_id = @pluginId AND (
                (@rollbackId IS NULL AND r.digest = @revision) OR
                c.id = (SELECT check_id FROM plugin_releases WHERE id = @rollbackId AND plugin_id = @pluginId))
            ORDER BY c.id DESC LIMIT 1
            """, new { pluginId, revision, rollbackId, ct }, tx)
            ?? throw new PublicationConflict("No matching staged revision.");
        if (rollbackId.HasValue)
            revision = await db.QuerySingleAsync<string>("SELECT digest FROM plugin_releases WHERE id = @rollbackId",
                new { rollbackId, ct }, tx);
        if (revision != PluginPreview.Digest(candidate.Archive))
            throw new PublicationConflict("The staged archive failed verification.");
        var current = await MembersAsync(db, tx, active.ReleaseId, ct);
        var mapping = rollbackId.HasValue ? await MembersAsync(db, tx, rollbackId, ct) : current;
        var previous = await db.QuerySingleOrDefaultAsync<byte[]>(
            "SELECT archive FROM plugin_revisions WHERE plugin_id = @pluginId AND digest = @digest",
            new { pluginId, digest = active.Digest, ct }, tx);
        var owners = await OtherNamesAsync(db, tx, pluginId, ct);
        var contender = await db.QuerySingleOrDefaultAsync<string>(
            """
            SELECT status FROM plugin_revisions WHERE plugin_id = @pluginId AND digest <> @revision
                AND version = @version AND status <> 'rejected' ORDER BY status = 'approved' DESC LIMIT 1
            """, new { pluginId, revision, version = candidate.Version, ct }, tx);
        tx.Commit();

        // No writer is held while parsing, building archives and running the local model.
        var inspection = PluginReader.InspectZip(candidate.Archive);
        if (!_bindings.TryGetValue(pluginId, out var binding) || inspection.Name != binding.ManifestName ||
            candidate.Policy != PluginRevisionRepository.PolicyVersion || inspection.Version != candidate.Version ||
            JsonSerializer.Serialize(inspection, PluginReportContext.Default.PluginInspection) != candidate.Report)
            throw new PublicationConflict("The binding or inspection changed. Submit a new revision.");

        var names = inspection.Skills.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        var aliases = request?.Aliases ?? mapping.Where(m => m.Name != m.OriginalName && names.Contains(m.OriginalName))
            .ToDictionary(m => m.OriginalName, m => m.Name, StringComparer.Ordinal);
        if (aliases.Any(a => !names.Contains(a.Key) || string.IsNullOrWhiteSpace(a.Value)))
            throw new InvalidDataException("Every alias must map an original skill in this revision to a valid feed name.");
        var members = await projection.BuildAsync(candidate.Archive, aliases, ct, inspection);
        var warnings = inspection.Diagnostics.Select(d => $"{d.Category} {d.Path} — {d.Message}").ToList();
        if (candidate.SourceReview is { } review) warnings.Add(review);
        var blocks = new List<string>();
        if (candidate.Status == "rejected") blocks.Add("This revision was declined.");
        if (contender == "approved") blocks.Add("Another revision already owns this version.");
        if (contender == "pending") warnings.Add("Another pending revision claims this version.");
        var changes = new List<MemberChange>();
        var remaining = current.ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var member in members.OrderBy(m => m.Name, StringComparer.Ordinal))
        {
            var change = !remaining.Remove(member.Name, out var prior) ? "added" :
                prior.Digest == member.Digest && prior.OriginalName == member.OriginalName ? "unchanged" : "changed";
            var reason = member.BlockReason;
            if (prior is not null && prior.OriginalName != member.OriginalName)
                reason = $"'{member.Name}' belongs to '{prior.OriginalName}'. Choose a different alias for '{member.OriginalName}'.";
            if (owners.TryGetValue(member.Name, out var owner))
                reason = $"'{member.Name}' in {pluginId} conflicts with {owner}.";
            if (reason is not null) blocks.Add(reason);
            if (member.Verdict == "suspicious") warnings.Add($"SkillGuard flagged '{member.Name}' as suspicious.");
            if (member.Name != member.OriginalName && change != "unchanged")
                warnings.Add($"Check references to '{member.OriginalName}' in '{member.Name}'. Prose is preserved.");
            changes.Add(new MemberChange(member.Name, change, member.OriginalName, member.Digest, member.Verdict, reason));
        }
        foreach (var removed in remaining.Values)
        {
            if (removed.Name != removed.OriginalName)
                warnings.Add($"Removing the alias '{removed.Name}' for '{removed.OriginalName}'.");
            changes.Add(new MemberChange(removed.Name, "removed", removed.OriginalName, removed.Digest, null, null));
        }
        if (rollbackId.HasValue && (candidate.Status != "approved" || members.Count != mapping.Length ||
            members.Any(m => !mapping.Contains(new Member(m.OriginalName, m.Name, m.Digest)))))
            blocks.Add("The earlier release cannot be reproduced under the current policy.");
        var preview = new PluginPreview(pluginId, revision, candidate.Version, active.Generation, active.Digest,
            candidate.CheckId, candidate.SubmitterKeyId, candidate.ReportedCommit, candidate.SourceId,
            candidate.ResolvedCommit, scanner.Mode, changes.ToArray(),
            PluginPreview.CompareReferences(previous is null ? null : PluginReader.InspectZip(previous), inspection),
            warnings.ToArray(), blocks.ToArray()).Bind();
        return new Prepared(preview, members, rollbackId);
    }

    internal async Task<PublicationState> PublishAsync(string pluginId, PublicationRequest request,
        AuthenticatedOperator actor, CancellationToken ct)
    {
        var prepared = await PrepareAsync(pluginId, new PreviewRequest(request.Revision, request.Aliases), ct);
        if (prepared.Preview.ReviewToken != request.ReviewToken || prepared.Preview.Generation != request.Generation)
            throw new PublicationConflict(Stale);
        return await ActivateAsync(prepared, $"key/{actor.KeyId}", null, ct);
    }

    internal async Task<PublicationState> RollbackAsync(string pluginId, long generation, AuthenticatedOperator actor,
        CancellationToken ct)
    {
        var prepared = await PrepareAsync(pluginId, null, ct);
        if (prepared.Preview.Generation != generation) throw new PublicationConflict(Stale);
        if (prepared.Members.Any(m => m.Verdict == "suspicious"))
            throw new PublicationConflict("A restored member is suspicious. Preview and explicitly publish the earlier revision.");
        return await ActivateAsync(prepared, $"key/{actor.KeyId}", null, ct);
    }

    public async Task<bool> TryPublishAsync(string pluginId, string revision, long expectedGeneration,
        Func<SqliteConnection, SqliteTransaction, CancellationToken, Task<bool>> stillEligible, CancellationToken ct)
    {
        try
        {
            var prepared = await PrepareAsync(pluginId, new PreviewRequest(revision), ct);
            if (prepared.Preview.Generation != expectedGeneration || prepared.Preview.SourceId is not { } source ||
                !prepared.Preview.CanPublish || prepared.Preview.Warnings.Length != 0)
                return false;
            await ActivateAsync(prepared, $"source/{source}", stillEligible, ct);
            return true;
        }
        catch (Exception ex) when (ex is PublicationConflict or InvalidDataException)
        {
            return false;
        }
    }

    private async Task<PublicationState> ActivateAsync(Prepared prepared, string actor,
        Func<SqliteConnection, SqliteTransaction, CancellationToken, Task<bool>>? stillEligible, CancellationToken ct)
    {
        var preview = prepared.Preview;
        var pluginId = preview.PluginId;
        var revision = preview.Revision;
        if (!preview.CanPublish)
            throw new PublicationConflict(preview.Blocks[0]);

        using var db = new SqliteConnection(database.ConnectionString);
        await db.OpenAsync(ct);
        using var tx = db.BeginTransaction(deferred: false);
        var active = await CurrentAsync(db, tx, pluginId, ct);
        if (active.Generation != preview.Generation) throw new PublicationConflict(Stale);
        if (stillEligible is not null && (active.Paused || !await stillEligible(db, tx, ct)))
            throw new PublicationConflict("Automatic publication is no longer enabled for this check.");

        var owners = await OtherNamesAsync(db, tx, pluginId, ct);
        if (prepared.Members.Any(m => owners.ContainsKey(m.Name)))
            throw new PublicationConflict("A published name is now in use. Preview again and choose an alias.");

        // A competing claim, decline or another publication can happen while scanning.
        var updated = await db.ExecuteAsync(
            """
            UPDATE plugin_revisions SET status = 'approved'
            WHERE plugin_id = @pluginId AND digest = @revision AND status <> 'rejected'
              AND (@automatic = 0 OR status = 'pending')
              AND NOT EXISTS (SELECT 1 FROM plugin_revisions WHERE plugin_id = @pluginId AND version = @version
                  AND digest <> @revision AND (status = 'approved' OR (@automatic = 1 AND status = 'pending')))
            """, new { pluginId, revision, version = preview.Version, automatic = stillEligible is not null, ct }, tx);
        if (updated != 1) throw new PublicationConflict(Stale);
        long releaseId;
        if (prepared.RollbackId is { } target)
        {
            releaseId = target;
            var archives = await db.QueryAsync<byte[]>(
                "SELECT archive FROM plugin_members WHERE release_id = @target ORDER BY original_name",
                new { target, ct }, tx);
            if (!archives.Select(PluginPreview.Digest).SequenceEqual(prepared.Members
                .OrderBy(m => m.OriginalName, StringComparer.Ordinal).Select(m => m.Digest)))
                throw new PublicationConflict("Stored artifacts failed verification.");
        }
        else
        {
            if (active.Digest == revision && preview.Changes.All(c => c.Change == "unchanged"))
                throw new PublicationConflict("This release is already active.");
            releaseId = await db.ExecuteScalarAsync<long>(
                """
                INSERT INTO plugin_releases (plugin_id, digest, version, check_id)
                VALUES (@pluginId, @revision, @version, @checkId) RETURNING id
                """, new { pluginId, revision, version = preview.Version, checkId = preview.CheckId, ct }, tx);
            foreach (var member in prepared.Members)
            {
                using var insert = db.CreateCommand();
                insert.Transaction = tx;
                insert.CommandText = """
                    INSERT INTO plugin_members (release_id, original_name, name, description, digest, archive)
                    VALUES (@releaseId, @original, @name, @description, @digest, @archive)
                    """;
                insert.Parameters.AddWithValue("@releaseId", releaseId);
                insert.Parameters.AddWithValue("@original", member.OriginalName);
                insert.Parameters.AddWithValue("@name", member.Name);
                insert.Parameters.AddWithValue("@description", member.Description);
                insert.Parameters.AddWithValue("@digest", member.Digest);
                insert.Parameters.Add("@archive", SqliteType.Blob).Value = member.Archive;
                await insert.ExecuteNonQueryAsync(ct);
            }
        }

        var rollback = prepared.RollbackId.HasValue;
        var next = new Active(active.Generation + 1, releaseId, revision, rollback || active.Paused);
        return await SaveAsync(db, tx, pluginId, active, next, rollback ? "rollback" : "publish", actor,
            revision, JsonSerializer.Serialize(preview, PluginAdminContext.Default.PluginPreview), ct);
    }

    internal async Task<PublicationState> DeclineAsync(string pluginId, DeclineRequest request,
        AuthenticatedOperator actor, CancellationToken ct)
    {
        using var db = new SqliteConnection(database.ConnectionString);
        await db.OpenAsync(ct);
        using var tx = db.BeginTransaction(deferred: false);
        var active = await CurrentAsync(db, tx, pluginId, ct);
        if (active.Generation != request.Generation) throw new PublicationConflict(Stale);
        if (await db.ExecuteAsync(
            """
            UPDATE plugin_revisions SET status = 'rejected'
            WHERE plugin_id = @pluginId AND digest = @revision AND status = 'pending'
            """, new { pluginId, revision = request.Revision, ct }, tx) != 1)
            throw new PublicationConflict("Only a pending revision can be declined.");
        return await SaveAsync(db, tx, pluginId, active, active, "decline", $"key/{actor.KeyId}", request.Revision, null, ct);
    }

    internal async Task<PublicationState> WithdrawAsync(string pluginId, long generation,
        AuthenticatedOperator actor, CancellationToken ct)
    {
        using var db = new SqliteConnection(database.ConnectionString);
        await db.OpenAsync(ct);
        using var tx = db.BeginTransaction(deferred: false);
        var active = await CurrentAsync(db, tx, pluginId, ct);
        if (active.Generation != generation || active.ReleaseId is null) throw new PublicationConflict(Stale);
        return await SaveAsync(db, tx, pluginId, active, new Active(generation + 1, null, null, true),
            "withdraw", $"key/{actor.KeyId}", null, null, ct);
    }

    private async Task<PublicationState> SaveAsync(SqliteConnection db, SqliteTransaction tx, string pluginId,
        Active active, Active next, string action, string actor, string? candidate, string? review, CancellationToken ct)
    {
        var generation = next.Generation;
        var releaseId = next.ReleaseId;
        if (next != active)
            await db.ExecuteAsync(
                """
                INSERT INTO plugin_active (plugin_id, generation, release_id, paused)
                VALUES (@pluginId, @generation, @releaseId, @paused)
                ON CONFLICT(plugin_id) DO UPDATE SET generation = excluded.generation,
                    release_id = excluded.release_id, paused = excluded.paused
                """, new { pluginId, generation, releaseId, paused = next.Paused, ct }, tx);
        await db.ExecuteAsync(
            """
            INSERT INTO plugin_history (plugin_id, generation, action, actor, occurred_at, previous_id, release_id,
                                        candidate, mode, review)
            VALUES (@pluginId, @generation, @action, @actor, @now, @previous, @releaseId, @candidate, @mode, @review)
            """, new { pluginId, generation, action, actor, now = DateTimeOffset.UtcNow.ToString("O"),
                previous = active.ReleaseId, releaseId, candidate, mode = scanner.Mode, review, ct }, tx);
        ct.ThrowIfCancellationRequested();
        tx.Commit();
        return new PublicationState(pluginId, generation, next.Digest, next.Paused);
    }
}
