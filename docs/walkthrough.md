# Failing-to-passing walkthrough

Run from the checkout root with Docker running. The test runner starts PostgreSQL, loads [the baseline fixture](../fixtures/orders.sql), and launches the API. Each case starts from the same two synthetic orders.

## Reject the immediate candidate

```sh
LAB_GATE_MIGRATION=candidate dotnet test --project tests/Upgrade.Tests.csproj --configuration Release --filter-method UpgradeTests.GateRequiresV1Write
```

With the Docker engine in WSL, use PowerShell from the checkout root.

```powershell
wsl.exe env LAB_GATE_MIGRATION=candidate bash scripts/test-wsl.sh --filter-method UpgradeTests.GateRequiresV1Write
```

The gate requires HTTP `201` and a persisted row. The candidate starts with two rows and zero missing dispatch methods. The V1 write returns HTTP `500` with PostgreSQL SQLSTATE `23502` on `dispatch_method`. The gate exits nonzero and the failed order is absent.

## Pass the staged rollout

```sh
dotnet test --project tests/Upgrade.Tests.csproj --configuration Release --output Detailed
```

```powershell
wsl.exe bash scripts/test-wsl.sh --output Detailed
```

The same V1 gate now runs against the nullable expansion and passes. The full suite also confirms the candidate block and verifies overlapping V1/V2 writes, the V2 read fallback, app rollback, and final enforcement. The run ends with seven rows, including orders from before the expansion, during both versions' overlap, during rollback and after enforcement.

CI shows the failed candidate gate and the separate passing staged suite. Its candidate check requires the specific PostgreSQL rejection and the missing row before treating the failure as expected.
