# Releasing

This repository publishes every integration package from one tag. The version comes from MinVer;
`Directory.Build.props` sets the minimum to `0.1` and the development prerelease to `preview.2`.

## Versioning

* Tags use the `v` prefix: `v0.1.0-preview.2`.
* The single tag version applies to every package currently in the repository.
* The Nacos packages already have `0.1.0-preview.1` on nuget.org, so the first release from this
  repository must be `0.1.0-preview.2` or later.
* Adding an integration later releases it together with the existing packages. If independent
  cadences become necessary, switch to per-package tag prefixes in a separate change.

## Gates

A release tag is only pushed after:

1. `dotnet build Lolitacoding.Aspire.slnx -c Release` finishes with 0 warnings and 0 errors.
2. `dotnet test tests/Lolitacoding.Aspire.Nacos.Tests/Lolitacoding.Aspire.Nacos.Tests.csproj -c Release --no-build`
   passes.
3. `dotnet pack Lolitacoding.Aspire.slnx -c Release -o artifacts` produces one `.nupkg` and one
   `.snupkg` per package, each with `lib/net11.0`, `README.md`, the nuspec and `icon.png`.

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

## First release checklist

1. Confirm `NUGET_PUBLISH_ENABLED` is `true` and `NUGET_USER` exists.
2. Create and push `v0.1.0-preview.2`.
3. Wait for `build`, `pack` and `publish` to pass.
4. Verify the two package pages and their symbol packages on nuget.org.
5. Create a GitHub release from the tag.
