# Review and publish a plugin

Bind a stable registry ID to the expected manifest name in `SkillServer:PluginBindings`.
Configure operator authentication before startup. A trusted operator uses the usual
Bearer key over HTTPS. Every route below requires it, including reads. Never give
this key to an unattended upload job. No registry ID or review token grants access.

All routes share the prefix `/api/v1/plugins/{pluginId}`.

| Method and path | Input | Result |
| --- | --- | --- |
| POST `revisions` | Reviewed ZIP, optional `X-Plugin-Commit` header | Private revision with an exact SHA-256 digest |
| GET `revisions` | | Current generation, release, pause state and candidates with their latest provenance |
| POST `preview` | JSON with `revision` and optional `aliases` | File changes, scan results, warnings, blocks and review token |
| POST `publish` | JSON with `revision`, `generation`, `reviewToken` and the same alias choice | Active release and new generation |
| POST `decline` | JSON with `revision` and `generation` | Reject that pending revision and keep the feed unchanged |
| POST `rollback` | JSON with `generation` | Restore the prior approved local release and pause automatic publication |
| POST `withdraw` | JSON with `generation` | Remove the plugin from discovery and pause automatic publication |
| GET `history` | | Actions, actors, timestamps, previous and new digests, policy and review details |

An uploaded commit is a claim. A server check records its own source ID and resolved
commit. Approval covers the exact distribution and its review. The server repeats the
review before publication. It commits every member and the new active pointer in one
SQLite transaction. A stale generation, declined candidate or name conflict cannot
replace the release. After a lost response or HTTP 409, read the current state and
history before another attempt. A rollback advances the generation even if the same
digest was active before.

The optional JSON object `"aliases":{"review":"team-review"}` replaces the release's
mapping. Omit it to inherit aliases for surviving original names. Send an empty
object to clear all aliases. Review references after renaming. The server edits only
the declared skill name in the distributed Markdown. It retains the original source
ZIP. A new alias changes the distributed archive digest. The server never transfers an
alias to a renamed upstream skill.

The configured SkillGuard policy applies to each resulting skill and its references.
Off skips inference. Normal requires manual review of suspicious results. Strict
blocks them. Both enabled modes block malicious results and scanner failures.
A rollback checks the restored bytes against current policy and current name owners.
If a restored member scores suspicious under Normal, review and explicitly publish the
earlier revision with its saved aliases. A generation alone cannot approve that warning.

Only approved member archives enter [the public feeds](plugin-feeds.md).
An old link continues to serve its approved bytes after an update or withdrawal.
Use access controls on the registry itself for internal material. Pending ZIPs,
inspection reports, provenance and history remain private. Back up the SQLite
database along with the existing data volume. Each release retains its member
archives for old links and offline recovery.
