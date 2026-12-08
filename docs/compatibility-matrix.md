# Compatibility matrix

Both versions use `POST /orders` and `GET /orders/{id}`. The tests start each version separately against the same PostgreSQL schema. V1 writes `id` and `sku`, leaving `dispatch_method` null in the expanded schema. V2 also requires `dispatchMethod` in its write request and returns `standard` when reading a legacy null.

| Database state | V1 | V2 | Meaning for the rollout |
| --- | --- | --- | --- |
| Baseline | Reads and writes the original order shape. | Deploy after expansion. | Existing service continues. |
| Immediate candidate | Old insert returns HTTP `500` with PostgreSQL `23502`. | Candidate gate blocks deployment. | Existing rows passed the backfill check. The active V1 writer still fails. |
| Expanded | Reads orders and accepts legacy write requests during overlap and rollback. | Writes explicit methods and reads legacy nulls as `standard`. | Route writes by request shape. Requests that must store an explicit dispatch method need V2. Keep the expanded schema on app rollback. |
| Contracted | Retired. PostgreSQL rejects an insert that still omits `dispatch_method`. | Reads and writes orders with the required field. | The previous writer leaves the supported rollback window when the final migration commits. |

The staged test preserves both starting orders, the V1 orders created before and during expansion, the V1 rollback order, and the V2 order with an explicit `express` method. Final verification also creates and reads a new V2 order.
