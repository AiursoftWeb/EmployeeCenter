# Legacy finance migration and read-only cutover

P7 imports legacy `Reimbursement` and `CollectionRecord` history into the new finance model. It never calls normal payment, receipt posting, ledger, project-cost, or approval workflows. Missing master-data mappings remain failures; do not substitute “close” projects, customers, companies, invoices, or accounts.

Legacy `CollectionChannel` and `CollectionRecord` amounts remain fixed signed `long` minor units at exactly 100 units per major unit, independent of managed currency decimal places. Their compatibility UI accepts at most two decimals, and writes use checked exact conversion; overprecision is rejected rather than truncated.

## Preconditions

1. Deploy the P7 binary and apply the provider migration, but leave legacy writes enabled and `Legacy_Finance_Migration_Enabled=False` until the approved window.
2. Grant `CanMigrateLegacyFinance` only to the migration operator.
3. Prepare version-controlled, reviewed mapping input:
   - reimbursements: active project cost object, exact category map (or deliberately configured fallback), mapping version;
   - collections: each legacy ID mapped to exact SalesInvoice, customer, active project, owning company, active asset finance account, and currency exponent `0..4`.
4. Configure only approved attachment roots. The UI stores their SHA-256 identifiers in batch configuration, not absolute paths.

## Dry run

1. Set `Legacy_Finance_Migration_Enabled=True`; keep legacy write switches enabled during investigation.
2. Open **Administration → Finance → Legacy Finance Migration**.
3. Submit **Dry run** with a bounded batch (`1..500`), cursor or explicit IDs, mapping version, mapping JSON, and approved roots. Dry runs do not create finance targets or copy attachments. A warning records that sources were not frozen.
4. Review **Details**, **Failures**, and **Reconciliation**. Export JSON/CSV. Resolve every missing mapping/unresolved reference and investigate all warnings. Missing attachments are recorded without stopping other aggregates.
5. Record the clean dry-run batch ID. Supply it as **Dry-run evidence batch** during apply when any attachment path is present; apply compares the streamed SHA-256 before copying and reports changed files.
6. Repeat with a new mapping version when configuration changes. Never treat a source/config fingerprint conflict as a harmless skip.

## Backups immediately before freeze

### SQLite

Prefer the SQLite online backup command while the application still owns the database:

```bash
sqlite3 '<DB_PATH>' ".backup '<BACKUP_DIR>/employeecenter-<UTC>.db'"
sqlite3 '<BACKUP_DIR>/employeecenter-<UTC>.db' 'PRAGMA integrity_check;'
```

The integrity result must be `ok`. If using filesystem copy instead, stop all writers and copy the database **with its current `-wal` and `-shm` files as one consistent set**; never copy only the main file while WAL mode is active. Record file sizes and SHA-256 checksums.

### MySQL

Use an engine-consistent snapshot or a transaction-consistent dump and retain trigger/routine/event definitions and replication coordinates where applicable:

```bash
mysqldump --host='<HOST>' --user='<USER>' --password \
  --single-transaction --quick --triggers --routines --events \
  --source-data=2 '<DATABASE>' > '<BACKUP_DIR>/employeecenter-<UTC>.sql'
sha256sum '<BACKUP_DIR>/employeecenter-<UTC>.sql'
```

Do not place passwords on a shared command line; use the prompt or protected option file. Record GTID/binlog position, server version, transaction isolation, snapshot time, and restore prerequisites.

### Attachments

Snapshot the entire Vault/attachment store at the same cutover point. Use storage-native immutable snapshot/versioning when available. Otherwise, with writers frozen, create a protected copy and manifest:

```bash
find '<VAULT_ROOT>' -type f -print0 | sort -z | xargs -0 sha256sum > '<BACKUP_DIR>/vault-<UTC>.sha256'
```

Protect manifests because paths may contain business-sensitive names. Verify the snapshot can be read.

## Freeze, final delta, and reconcile

1. Set `Legacy_Reimbursement_Writes_Enabled=False` and `Legacy_Collection_Writes_Enabled=False`. Confirm old GET routes still render and every old POST mutation returns HTTP 409. Do not rely on hidden buttons.
2. Keep `Legacy_Finance_Migration_Enabled=True` and run one final dry-run delta from the last cursor/explicit IDs.
3. Run bounded **Apply** batches. The server rejects apply unless the relevant source is frozen. Each legacy aggregate gets its own transaction, so a bad row cannot roll back unrelated rows.
4. Rerun the same input to prove successful records skip idempotently. Changed source/config is a conflict and does not mutate the prior target.
5. Reconcile until there are no failed/unresolved records or invariant failures. Specifically verify:
   - source/target counts and decimal totals by status/currency;
   - claim total = active item total = full cost allocation;
   - receipt amount is not exceeded by active allocations;
   - receivable settled amount equals active allocation total;
   - invoice/customer/project/company/account and currency relationships;
   - no duplicate legacy identities;
   - Payment, Ledger transaction, and ProjectCost counts/effects did not change because of migration;
   - every attachment warning has an accepted disposition.
6. Type `FINALIZE-READ-ONLY` only after independent sign-off. Finalize requires a clean completed apply and reconciliation and creates an irreversible database cutover marker for both legacy sources. The marker overrides settings and configuration, so removing a `False` override cannot re-enable writes and a later `True` override is rejected. Preserve old GET routes indefinitely for historical links.

Running batches carry a database execution lease. **Abandon** atomically revokes it and records the operator, time, reason, and explicit `Abandoned` terminal status; a worker with the old lease cannot commit another aggregate or overwrite the terminal state. Retry failed aggregates only through the permission- and anti-forgery-protected migration actions. A matching successful/idempotently skipped retry audibly supersedes the old failure; failures without that explicit matching resolution continue blocking cutover.

Historical paid/settled imports visibly carry `ImportedWithoutLedgerEvidence`; they do not fabricate approval tasks or ledger transactions. A collection receipt is allocated only when status and converted amounts reconcile exactly.

## Restore drill

Before production sign-off, restore into an isolated environment:

1. Restore the database at the recorded provider/version and the matching attachment snapshot.
2. For SQLite run `PRAGMA integrity_check;`. For MySQL inspect restore errors, row counts, constraints, triggers, and recorded coordinates.
3. Point an isolated P7 binary at the restored pair, verify old GET routes, attachment hashes/downloads, batch reports, legacy identities, and reconciliation.
4. Record RTO/RPO, commands, operator, duration, checksums, and evidence. A backup without a successful drill is not accepted.

## Rollback

Application/config rollback is safe only before new-version writes that an old binary cannot understand. Stop all writers first. Roll back the binary and switches together, or restore the **complete pre-cutover database and matching Vault snapshot together**. Never mix a restored database with post-cutover attachments (or vice versa), never manually delete migrated targets, and never run migration `Down` against the production copy as a substitute for full restore.

If rollback occurs after P7 target activity, retain the affected system read-only, preserve logs/outbox/batches, and perform an audited forward-recovery plan. Test rollback on a clone and obtain finance/data-owner approval before changing production.
