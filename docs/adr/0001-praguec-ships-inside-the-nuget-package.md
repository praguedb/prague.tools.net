# ADR-0001: praguec ships inside the NuGet package and runs from MSBuild

- **Status:** accepted, 2026-11-28
- **Rules on:** [praguec#44](https://github.com/praguedb/praguec/issues/44), *does praguec run during the .NET build or before it?*
- **Overrides:** praguec [ADR-0002](https://github.com/praguedb/praguec/blob/main/docs/adr/0002-praguec-is-written-in-go.md), on one point: *"no NuGet native assets"*

## Context

praguec#44 found two answers in the record. The map's Integration row said an
MSBuild task writes files to disk before `csc`, the Grpc.Tools model. ADR-0002
said praguec runs before the build, the way `buf generate` does, and that it
would not ship as NuGet native assets: one static binary per platform, *"no
codesigning story for a NuGet-extracted executable, and no exec bit to lose."*

The owner asked for the first: a package a project references, which takes
schema files, local or from a git repository at a tag, and generates C# before
the build with no separate install.

## Decision

Prague.Tools is a development-dependency NuGet package shaped like Grpc.Tools:

- `tools/<rid>/praguec[.exe]` for linux, osx and win on x64 and arm64, the
  binaries from the praguec GitHub release, checked against the release's
  `.sha256` file and its build-provenance attestation before packing;
- `build/Prague.Tools.props` and `.targets`, which add a `PragueSchema` item
  and run praguec before `CoreCompile`;
- a small MSBuild task assembly for the parts targets cannot express well:
  fetching remote schemas into a cache, recording the commit a tag resolved to,
  and copying only changed output.

The binary is chosen by the machine running the build, not by the project's
`RuntimeIdentifier`.

## Consequences

- Every machine that compiles a consumer runs praguec. The package carries it,
  so nothing extra is installed, at about 9 MiB per package version.
- The exec bit NuGet drops is restored on first use (`chmod +x`, then retry),
  as Grpc.Tools does.
- Generated code is an intermediate artifact. It lands under
  `$(IntermediateOutputPath)prague/` by default and is not committed.
  `PragueOutputDir` moves it.
- `Prague.Feed.Cache`'s source generator skips files under `obj/`, `bin/` or
  `Generated/`, files named `*.g.cs` or `*.generated.cs`, and files whose first
  500 characters contain `auto-generated`
  ([prague-feed-cache.md §8.1](https://github.com/praguedb/praguec/blob/main/docs/research/prague-feed-cache.md)).
  The default output location trips the first of those. This is left open on
  purpose: the likely fix is in Prague.Feed.Cache, which should skip only its own
  output. Until then a project that uses it sets `PragueOutputDir` to a
  directory outside `obj/` and `bin/`. Prague.Tools does not rewrite praguec's
  output to dodge the checks. A header, if one is needed, is praguec's to emit.
  Resolved in Prague 0.11.0 (nanov/prague.net#136): the generator now skips only
  files that carry its own header line.
- The package version is the bundled praguec's version plus a release number of
  our own, from 0: praguec 0.1.0-rc.1 ships as 0.1.0-rc.1.0, 0.1.0-rc.1.1 and so
  on. Our own candidates are `<praguec>.<N>-rc.M`, on a stable praguec from N=1:
  semver gives a candidate on a praguec pre-release no place below its final,
  and NuGet rewrites `x.y.z.0-rc.M` as `x.y.z-rc.M`. A consumer reads the
  compiler version off the package version, and Prague.Tools never releases
  ahead of or apart from a praguec release.
