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

## Gates

A release tag is only pushed after:

1. `dotnet build Lolitacoding.Aspire.slnx -c Release` finishes with 0 warnings and 0 errors.
2. Both unit test projects pass:
   * `tests/Lolitacoding.Aspire.Nacos.Tests`
   * `tests/Lolitacoding.Aspire.RocketMQ.Tests`
3. `dotnet pack Lolitacoding.Aspire.slnx -c Release -o artifacts` produces one `.nupkg` and one
   `.snupkg` per package, each with `lib/net11.0`, `README.md`, the nuspec and `icon.png`.
4. The RocketMQ container integration tests pass on a machine with Docker or Podman:
   `tests/Lolitacoding.Aspire.RocketMQ.IntegrationTests`. CI runs them for pushes to `main` and for
   tags, but not for pull requests, because they pull and start the official RocketMQ images.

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
