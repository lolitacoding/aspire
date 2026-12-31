# Releasing

Each integration's hosting and client packages share a revision. A tag selects which packages
to publish after CI builds and tests the full solution.

## Versioning

* `Directory.Build.props` derives `Version` from `AspireVersion` and `PackageRevision`.
* For an update targeting the same Aspire release, increment the component's `PackageRevision`.
  For example, revision `1` on Aspire `17.0.1` produces package version `17.0.1.1`.
* When moving to a new Aspire release, reset all revisions to `0` to use the three-part
  Aspire version. Update `AspireVersion`, the `Aspire.*` versions in `Directory.Packages.props`,
  and the `Microsoft.Extensions.*` pins in the same change.

| Example tag | Packages to publish |
| --- | --- |
| `nacos-v17.0.1.1` | Nacos hosting and client |
| `rocketmq-v17.0.1.1` | RocketMQ hosting and client |
| `v17.0.2` | All integrations at the same version |

The publish job checks that every selected package and symbol package matches the tag version
before signing in to NuGet.

## SDK dependency policy

Runtime dependencies in `Directory.Packages.props` use inclusive minimum versions with no upper
bound, for example `[0.3.0,)`. NuGet's plain `0.3.0` notation has the same minimum-version meaning;
`[0.3.0]` would lock the dependency to one version and must not be used. Floating versions are not
a substitute for a tested minimum. Keep the security dependency floors when updating SDKs.

The Nacos client requires `Lolitacoding.Nacos >= 0.3.0`. The retired standalone
`Lolitacoding.Nacos.Extensions.DependencyInjection` package must not be included: its types now
live in the core assembly. Rebuild consumers when migrating from older SDKs. Consumers may select
newer SDK versions, but breaking SDK changes still need compatibility testing and adaptation.

`tools/Validate-Packages.ps1` checks the dependency ranges in all four generated nuspecs using
NuGet's version parser. CI runs the same script and rejects exact versions, upper bounds,
exclusive minimums, floating versions and the retired DI dependency before publication.

## Gates

A release tag is only pushed after:

1. `dotnet build Lolitacoding.Aspire.slnx -c Release` finishes with 0 warnings and 0 errors.
2. Both unit test projects pass:
   * `tests/Lolitacoding.Aspire.Nacos.Tests`
   * `tests/Lolitacoding.Aspire.RocketMQ.Tests`
3. `dotnet pack Lolitacoding.Aspire.slnx -c Release -o artifacts` produces one `.nupkg` and one
   `.snupkg` per package. Each NuGet package contains `lib/net11.0`, `README.md`, the nuspec and
   `icon.png`; its matching symbol package contains the PDB and nuspec.
   Run `pwsh -File tools/Validate-Packages.ps1 -ArtifactDirectory artifacts` to validate the
   package contents, matching symbol packages and SDK dependency policy. Use an empty output
   directory so packages from older versions cannot enter the release.
4. The RocketMQ container integration tests pass on a machine with Docker or Podman:
   `tests/Lolitacoding.Aspire.RocketMQ.IntegrationTests`. CI runs them for pushes to `main` and for
   tags, but not for pull requests, because they pull and start the official RocketMQ images.
   The CI job sets `ROCKETMQ_TESTS_ASSUME_CONTAINER_RUNTIME=1`, so an unavailable runtime fails
   the gate instead of allowing the entire suite to pass by skipping. Local runs still skip when
   a runtime is not installed. The persistence test consumes a message sent before a full restart;
   merely starting successfully against an empty store is not sufficient.
5. The Nacos container test passes: `tests/Lolitacoding.Aspire.Nacos.IntegrationTests` starts the
   sample, verifies its initial configuration, then publishes a change and verifies hot reload.
   CI sets `NACOS_TESTS_ASSUME_CONTAINER_RUNTIME=1` to require actual container execution.

The RocketMQ Dashboard is pinned by the multi-platform `DashboardSHA` image digest. To update it,
resolve the replacement image's digest, run the container tests against it, and commit the verified
digest with the change. Keep the Nacos server's fixed image tag aligned with its container tests too.

## Trusted publishing

The `publish` job uses GitHub OIDC through `NuGet/login@v1`; no long-lived API key is stored.

The nuget.org Trusted Publishing policy must match:

* owner: `lolitacoding`
* repository: `aspire`
* workflow: `ci.yml`
* no environment
* scope/glob: `Lolitacoding.Aspire.*`

The repository needs the secret `NUGET_USER` (the nuget.org profile name) and the variable
`NUGET_PUBLISH_ENABLED=true`.

## Release checklist

1. Confirm `NUGET_PUBLISH_ENABLED` is `true` and `NUGET_USER` exists.
2. Run the gates above locally, or let CI run them on `main`.
3. Create and push the tag matching the component and package version.
4. Wait for `build`, `pack`, `integration` and `publish` to pass.
5. Verify the selected package pages and their symbol packages on nuget.org.
6. Create a GitHub release from the tag.
