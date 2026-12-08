# Rolling Schema Upgrade Lab

A synthetic order API adds a required `dispatch_method`. The immediate migration backfills all existing rows, so its first data check passes. The next V1 write omits the column and fails with PostgreSQL SQLSTATE `23502`.

The staged rollout first adds a nullable column. Both API versions can write, V2 reads a null as `standard`, and the app can roll back to V1 while the expanded schema stays in place. After V1 writers retire, the final SQL migration backfills nulls and makes the field required.

- [Failing-to-passing walkthrough](docs/walkthrough.md)
- [Compatibility matrix](docs/compatibility-matrix.md)
- [Rollout and rollback runbook](docs/runbook.md)

## Run the lab

Use the .NET 10 SDK and Docker with Linux containers. Run from the checkout root.

```sh
dotnet test --project tests/Upgrade.Tests.csproj --configuration Release
```

If the Docker engine runs inside WSL, run this from PowerShell with the checkout as the current directory.

```powershell
wsl.exe bash scripts/test-wsl.sh
```

The WSL script runs .NET 10 in a disposable SDK container. It mounts the local Docker socket for Testcontainers and reads the checkout through a read-only mount. Testcontainers starts PostgreSQL 17 and uses a fresh schema for each case. The tests start the API in V1 or V2 mode on loopback and exercise it through HTTP.

GitHub Actions runs the same V1 compatibility gate against the immediate candidate. It checks that the failure came from the expected column and SQLSTATE, then requires the full staged suite to pass.
