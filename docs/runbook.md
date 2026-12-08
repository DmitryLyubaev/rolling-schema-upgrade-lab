# Rollout and rollback runbook

This runbook covers the lab's one PostgreSQL table and the two tested API versions. Use the [walkthrough](walkthrough.md) to rehearse with a disposable PostgreSQL instance.

| Step | Action | Verify before proceeding |
| --- | --- | --- |
| 1. Baseline | Start with [001](../migrations/001-baseline.sql) and [the two-order fixture](../fixtures/orders.sql). | V1 saves and reads an order. |
| 2. Expand | Apply [002](../migrations/002-expand.sql) with V1 active. The new column accepts nulls. | The live V1 write probe returns `201` and the row exists. |
| 3. Deploy V2 | Bring up V2 during the compatibility window. Route legacy writes to V1 and writes with an explicit dispatch method to V2. | Each version writes using its own request shape. V2 reads old nulls as `standard` and keeps explicitly selected methods. |
| 4. Retire V1 | Move clients to the V2 request shape, route writes to V2, and confirm that V1 instances and in-flight writes have finished. | V2 is serving reads and writes, and all expected orders are present. |
| 5. Contract | Apply [003](../migrations/003-contract.sql). The transaction locks the lab table, fills remaining nulls with `standard`, and enforces `NOT NULL`. | Zero nulls, V2 can still create and read an order, and the existing V2 `express` order is unchanged. |

## Roll back the app

During the expanded-schema window, route legacy writes back to V1. Keep migration 002 in place so the dispatch methods already saved by V2 remain stored. New writes that must save an explicit dispatch method need a V2 writer. For a full app rollback, pause those writes while V2 is offline.

Verify that V1 can read an order written by V2 and save a legacy order. When V2 returns, check that it still sees the stored dispatch methods and reads the rollback order as `standard`.

**The commit of migration 003 is the rollback boundary.** After it commits, a V1-style insert fails on the required column. Keep a V2-compatible writer during recovery. Returning to V1 at that point requires a separately reviewed schema change.

If the final migration cannot acquire the lock, leave the staged schema in place and check the writers before retrying. The lab verifies the sequence with synthetic data and does not measure production lock duration.
