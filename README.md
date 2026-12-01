# Prague.Tools

Compiles `.prague` schemas to C# before `csc` runs. The schemas can be files in
your project or files in a git repository at a tag, branch or commit. The
package carries [praguec](https://github.com/praguedb/praguec) for Linux, macOS
and Windows on x64 and arm64, so there is nothing else to install.

It works the way Grpc.Tools does for `.proto` files.

```xml
<ItemGroup>
  <PackageReference Include="Prague.Tools" Version="0.1.0-rc.4.0" />
  <PackageReference Include="MessagePack" Version="3.1.12" />
</ItemGroup>

<ItemGroup>
  <!-- Local files -->
  <PragueSchema Include="schemas/**/*.prague" />

  <!-- A file from another repository, at a tag -->
  <PragueSchema Include="currency.prague"
                Repository="https://github.com/org/schemas.git"
                Ref="v1.4.0"
                Path="prague" />
</ItemGroup>
```

`dotnet build` then generates the C# types and compiles them with the rest of
the project.

Prague.Tools is a development dependency: it adds nothing to your output and
does not flow to projects that reference yours. The generated code is
MessagePack-CSharp code, so the project references `MessagePack` itself, plus
any `Prague.*` runtime packages its schemas use.

## Schemas

| Metadata | Meaning |
|---|---|
| `Include` | Local item: a path relative to the project; globs work. Remote item: one file under `Path` when it ends in `.prague` and has no `Files`; otherwise a folder in the repository (`.` for all of it), which `Path` defaults to. Unique in the project. Never a wildcard: MSBuild would expand it against your own disk, where it matches nothing, and the item would disappear without an error. |
| `Repository` | A git URL. Setting it makes the item remote. |
| `Ref` | A tag, a branch, or a full commit SHA. Required for remote items. |
| `Path` | A directory inside the repository (`.` for the root). Only that directory is checked out, and it becomes an import root. Set it to take a folder under another name (two `schemas` folders from two repositories); `Include` is then only a name. |
| `Files` | Remote named items: globs, `;`-separated, matched inside `Path` in the checkout. `*` and `?` stay within one directory, `**` spans directories. Default `**/*.prague`. A pattern that matches nothing is an error. |
| `ExcludeFiles` | Remote named items: globs removed from what `Files` matched. |
| `Generate` | `false` makes the item an import root only: a remote item is still fetched and locked, and its folder (a local item's folder, or a local file's) serves `import`s for the other schemas, but nothing in it is generated and `Files` need not match. |
| `ImportRoots` | More directories to resolve `import` against, `;`-separated, relative to the project. |

A remote item whose `Include` is a folder takes every schema in it. `Files`
and `ExcludeFiles` narrow that:

```xml
<!-- Every .prague under schemas/, at the tag -->
<PragueSchema Include="schemas"
              Repository="https://github.com/org/svc-currency-manager.git"
              Ref="currency-manager-schemas/v1.0.0" />

<!-- Some of them -->
<PragueSchema Include="schemas" Repository="..." Ref="..."
              Files="exchange-rate.prague;fx/**/*.prague" ExcludeFiles="fx/internal/*.prague" />

<!-- Two schemas/ folders from two repositories: name them, and give the folder as Path -->
<PragueSchema Include="wallet" Repository="..." Ref="..." Path="schemas" />
```

Every selected file is generated. A schema that a selected file imports, but
that is not selected itself, is resolved for the import and not generated. A
schema selected by two items is an error (`PRAGUETOOLS011`), as is a name used
twice (`PRAGUETOOLS009`). The whole repository is taken only when asked for,
with `Include="."` or `Path="."`, and the build lists what it took.

praguec searches import roots in this order: each item's `ImportRoots`, then
each remote item's `Path` directory, then the directory of each schema. A local
schema can therefore import a remote one by name:

```xml
<PragueSchema Include="enums.prague" Repository="https://github.com/org/schemas.git" Ref="v1.4.0" Path="prague" />
<PragueSchema Include="schemas/order.prague" />   <!-- import "enums.prague"; -->
```

`///` doc comments in a schema become XML doc comments on the generated types
and members, so with `GenerateDocumentationFile` they reach IntelliSense.

When the types of the imported schemas already come from elsewhere, for
example from the publisher's contracts package, take the folder for its imports
only:

```xml
<PragueSchema Include="schemas" Repository="https://github.com/org/svc-currency-manager.git"
              Ref="currency-manager-schemas/v1.0.0" Generate="false" />
<PragueSchema Include="Caches/funds.prague" />   <!-- imports exchange-rate.prague -->
```

Without a `prague.mod`, praguec generates code only for the files you list. An
import makes a schema's types visible to the importer but does not generate
them, so list every schema whose types you need. With a `prague.mod`, see
[below](#praguemod).

## Remote schemas

The first build that needs `Repository` at `Ref` fetches it with your
machine's `git`, so your credential helper, SSH keys and `url.insteadOf`
rules apply, and private repositories work the same as on the command line.
The fetch is shallow and sparse to `Path`. `GIT_TERMINAL_PROMPT=0` is set so a
missing credential fails the build instead of waiting for input.

The checkout goes into a per-machine cache keyed by repository, commit and
path: `$PRAGUE_CACHE` if set, otherwise `~/.cache/prague` (`$XDG_CACHE_HOME`
is honoured) or `%LOCALAPPDATA%\prague\cache` on Windows. Later builds, and
other projects on the same machine, reuse it.

### prague.lock

The commit a tag or branch resolved to is written to `prague.lock` next to the
project:

```
# prague.lock: the commit each remote PragueSchema Ref resolved to. Commit this file.
https://github.com/org/schemas.git v1.4.0 4f221ecce8c8f5a3cc3008a9564d8cced20e76e2
```

Commit the file. A ref that is in the lock builds the locked commit, so a moved
tag is never followed silently. When a build has to fetch anyway (a new machine,
a cleared cache) it checks the ref, and if the ref has moved it reports
`warning PRAGUETOOLS010` and still builds the locked commit. To follow the move:

```sh
dotnet build -p:PragueUpdateLock=true
```

A full commit SHA as `Ref` needs no lock entry.

With the cache warm and every ref in the lock, a build makes no network calls
and does not run git. `-p:PragueOffline=true` makes that a rule: a schema that
is not cached is then an error.

### prague.mod

praguec can resolve remote schemas itself. A repository has one `prague.mod`,
at its root. It names the repository's module, the folders it publishes, and the
modules it requires, by version:

```
module github.com/org/svc-bo-api
prague 1
require github.com/org/svc-currency-manager/schemas v1.0.0
```

A published folder `schemas` is versioned by git tags `schemas/vX.Y.Z`. A schema
imports a module's file by path:

```
import "github.com/org/svc-currency-manager/schemas/exchange-rate.prague";
```

```xml
<PragueSchema Include="Caches/*.prague" />
```

Prague.Tools finds the `prague.mod` the way praguec does, walking up from each
local schema's directory. When it finds one:

- Each project generates exactly the files it lists. An imported file, from
  this repository or a remote one, is generated only when its require says
  `generate=used` or `generate=all`. Another project's types come through a
  `ProjectReference`.
- praguec fetches the modules and writes `prague.lock` beside `prague.mod`,
  with a content hash per module. A remote `PragueSchema` item is then an error
  (`PRAGUETOOLS012`): use `require` instead.
- Generation reruns when `prague.mod` or `prague.lock` changes, or any
  `.prague` file in the repository (outside `bin`, `obj`, `.git` and
  `node_modules`) or in a directory that `replace <module> => <dir>` points
  at. A replaced module is read from disk, never fetched or locked, so it also
  builds offline.
- `PragueOffline`, `PragueUpdateLock` and `PragueCacheRoot` keep their meaning.
  `PragueUpdateLock` runs `praguec mod download -update`, which follows moved
  refs and rewrites the lock. The module cache is `mod/` under `PragueCacheRoot`
  when that is set, otherwise praguec's own.
- Design-time builds pass `--offline`. A module that is not cached yet skips
  generation until the first real build.

Edit `prague.mod` by hand or with `praguec mod require <module>@<version>`.

## Builds

**Output.** Generated files go to `$(IntermediateOutputPath)prague/`
(`obj/Debug/net10.0/prague/`) and are added to `Compile`. Set
`PragueOutputDir` to put them somewhere else. A directory inside the project
works; the files are not compiled twice.

**Generated code.** Prague.Tools writes an `.editorconfig` into the output
directory with `[*.cs]` set to `generated_code = true`. Analyzers and
`dotnet format` then skip praguec's output, so an `.editorconfig` that asks for
tabs does not fail on its 4-space indentation. The files themselves carry no
generated-code header.

**Incremental.** Generation runs only when a listed schema, the set of schemas,
their import roots, the output directory or the praguec binary changes. A new
Prague.Tools version counts, because the binary's path includes it. Files whose
content is unchanged keep their timestamps, so `csc` does not rebuild for
nothing. Files that praguec no longer writes are deleted. An imported schema
that is not itself a `PragueSchema` item is not tracked, so list it, or rebuild
after changing it.

**Design-time builds.** Visual Studio and Rider run the generator when they load
the project, so IntelliSense knows the types on a fresh clone. Design-time
builds never fetch. If a remote schema is not cached yet, generation waits for
the first real build.

**Diagnostics.** praguec reports in MSBuild's format, so schema errors show in
the error list with a file and position:

```
schemas/order.prague(12,26): error PRAGUEC0300: field tag must be greater than 0; ...
```

Prague.Tools' own errors and warnings use the `PRAGUETOOLS` prefix.

| Property | Default | |
|---|---|---|
| `PragueOutputDir` | `$(IntermediateOutputPath)prague/` | where generated `.cs` files go |
| `PragueLockFile` | `prague.lock` beside the project | the ref-to-commit record |
| `PragueUpdateLock` | `false` | re-resolve every `Ref` and rewrite the lock |
| `PragueOffline` | `false` | never touch the network |
| `PragueImports` | `none` without a `prague.mod`; with one, each require's `generate=` | which imported declarations praguec generates: `none`, `used` or `all` |
| `PragueCacheRoot` | see above | the schema cache |
| `PraguecPath` | the bundled binary | use another praguec |
| `PragueGit` | `git` on `PATH` | use another git |

The binary is chosen by the machine running the build, not by the project's
`RuntimeIdentifier`. On a host the package has no binary for, set `PraguecPath`.

## Prague's cache generator

Use Prague 0.11.1 or later with generated `[DataCache]` types.

- Before 0.11.0, Prague's cache generator skipped files under `obj/`. With the
  default output directory it saw no generated types, and the build failed with
  CS0246. On those versions, set `PragueOutputDir` to a directory outside `obj/`
  and `bin/` and not named `Generated`.
- Before 0.11.1, the cache classes it generates needed `ImplicitUsings` in the
  consuming project (CS0103 on `DateTimeOffset`, CS1061 on `AsSpan`).

The background is in
[ADR-0001](docs/adr/0001-praguec-ships-inside-the-nuget-package.md).

## Clients

A `client` declares the caches a service reads
([praguec's spec](https://github.com/praguedb/praguec/blob/main/docs/spec/protop/clients.md)):

```protop
client BoxOffice {
  consume SlimTicket;
  consume SlimShow;
}
```

praguec writes `BoxOfficeClient.cs` with one method, which registers each
consumed member as a cache with Prague.Kafka:

```csharp
services.AddPragueBoxOfficeCaches();                                // the "kafkaCaches" section
services.AddPragueBoxOfficeCaches(o => o.BootstrapServers = "...");
services.AddPragueBoxOfficeCaches(cluster: "events");
```

The project needs Prague and Prague.Kafka 0.13.0 or later. The consumed types
carry `[PragueReadOnly]`, which is new in 0.13.0, and before 0.12.1 a second
`AddKafkaCaches` call for a cluster compiles but is silently not consumed. So
when praguec writes a client, Prague.Tools checks the version NuGet resolved,
including a transitive one. A project that does not reference Prague.Kafka
fails with `PRAGUETOOLS013`, and one below 0.13.0 fails with
`PRAGUETOOLS014`. Prague 0.13.0 already brings Prague.Kafka 0.13.0.

Each project is its own praguec run. praguec checks the clients of one run
together: a table is consumed through one member only. It cannot check across
projects. Prague catches that case when the host starts, if two caches land on
one topic of one cluster. A client is generated only from the project's own
schemas, never from an imported file or a required module.
[`samples/Clients`](samples/Clients) builds one.

Registering caches by hand is still allowed, and Prague.Tools' analyzer only
comments on it:

- `PRAGUETOOLS101` (info): a direct `AddKafkaCaches` call. A client can declare
  those caches instead.
- `PRAGUETOOLS102` (warning): code registers a cache by hand that a client in
  the same project also registers. Keep one of the two. If they disagree on
  cluster or topic, the host fails at startup. A client in a referenced project
  is compiled code, so the analyzer cannot see what it registers.

Change either severity like any other diagnostic, for example
`dotnet_diagnostic.PRAGUETOOLS101.severity = warning` in `.editorconfig`.

## Developing

```sh
scripts/fetch-praguec.sh        # praguec release binaries -> artifacts/praguec/<version>/<rid>/
dotnet pack src/Prague.Tools -c Release -o artifacts/packages
MSBUILDDISABLENODEREUSE=1 dotnet test tests/Prague.Tools.Tests
```

`fetch-praguec.sh` downloads the archives for the version in `praguec.version`
and checks each against the release's `.sha256` file and with
`gh attestation verify`. Packing fails if any of the six binaries is missing.

The tests pack the package under a throwaway version and build small consumer
projects against it, using local `file://` git repositories for the remote
cases. They need no network after restore.

`samples/Sample` builds end to end against the packed package. It uses a local
schema and one from praguec's own repository at `v0.1.0-rc.1`:

```sh
rm -rf samples/.packages && dotnet run --project samples/Sample
```

Keep MSBuild node reuse off (`MSBUILDDISABLENODEREUSE=1`) while changing the
task. A reused node keeps the old task assembly loaded.

## Versions

A Prague.Tools version is the version of the praguec it bundles plus one number
of ours: `<praguec>.<N>`. N starts at 0 for each praguec version and goes up
with each Prague.Tools release on top of it.

| praguec | Prague.Tools |
|---|---|
| 0.1.0-rc.1 | 0.1.0-rc.1.0, 0.1.0-rc.1.1, ... |
| 0.1.0 | 0.1.0.0, 0.1.0.1-rc.1, 0.1.0.1-rc.2, 0.1.0.1, ... |

The version says which praguec you get. Our own release candidates are
`<praguec>.<N>-rc.M` and lead to `<praguec>.<N>`. They need a stable praguec
and an N of 1 or more:

- On a praguec pre-release, every Prague.Tools release is already a
  pre-release, and semver sorts any suffix on a pre-release label above the
  label itself (`0.1.0-rc.1.1-rc.1` would outrank `0.1.0-rc.1.1`). Release the
  next N instead.
- NuGet writes a stable `x.y.z.0` as `x.y.z`, so `0.1.0.0` appears as `0.1.0`
  (both resolve to the same package). An rc of N=0 would become `0.1.0-rc.1`
  and sort below the `0.1.0-rc.K.N` packages. Those packages, built on
  praguec's own candidates, are the candidates for `0.1.0.0`.

## Releasing

Actions > release > Run workflow. The workflow reads the praguec version from
`praguec.version` and takes the next N from the existing tags, so there is no
version to type. Tick `prerelease` for one of our own candidates (the
workflow refuses one the rules above forbid), and `dry-run` to pack and see the notes without tagging or
publishing. The workflow runs the tests on Linux, macOS and Windows, packs,
pushes the tag, attests the package, pushes it to nuget.org through
Trusted Publishing (no stored key: a policy on nuget.org trusts `release.yml`
in the `nuget` environment, and the secret `NUGET_USER` names the account)
and creates the GitHub release. A version containing `-` is
published as a pre-release on both. Stable releases run only from the default
branch.

To bundle a newer praguec, change `praguec.version` in a commit of its own
(`feat(praguec): bundle praguec 0.2.0`). The next release is then
`0.2.0.0`. The release notes group commits by their
[Conventional Commits](docs/agents/commits.md) type.
