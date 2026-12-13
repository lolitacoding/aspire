# Releasing

This repository publishes every integration package from one tag. The package version follows the
Aspire release the integrations are built and tested against: `Directory.Build.props` sets
`AspireVersion` and uses it as `Version`, so a release cannot drift from the Aspire version it
targets. The current version is **17.0.1**.

## Versioning

* Tags use the `v` prefix: `v17.0.1`.
* `AspireVersion` and `Version` are the same property value in `Directory.Build.props`.
* The single version applies to every package currently in the repository (Nacos and RocketMQ).
* The Nacos packages have `0.1.0-preview.1` on nuget.org; `17.0.1` is newer, so the jump is a
  normal upgrade for consumers.
* When moving to a new Aspire release, update `AspireVersion`, the `Aspire.*` versions in
  `Directory.Packages.props`, and the `Microsoft.Extensions.*` pins in the same change. The package
  version changes with `AspireVersion`, so the repository never needs a separate release number.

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
3. Create and push `v17.0.1`.
4. Wait for `build`, `pack`, `integration-tests` and `publish` to pass.
5. Verify the four package pages and their symbol packages on nuget.org.
6. Create a GitHub release from the tag.
