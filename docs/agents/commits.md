# Commit messages

The release notes group commits by their type. A message that skips the
convention still ships, but lands under "Other changes".

The version does not come from commits. It is the bundled praguec's version
plus our own release number (`0.1.0-rc.1.0`, `0.1.0-rc.1.1`, ...), and our own
candidates add `-rc.M` (`0.1.0.1-rc.1`); see the README under Versions.

## Format

```
<type>(<scope>)!: <summary>

<body: what changed and why, wrapped at 72>

BREAKING CHANGE: <what a user has to change>
```

`<scope>` and `!` are optional. The summary is imperative, lower-case after the
colon, no trailing period, under about 70 characters.

## Types

| Type | Use for |
|---|---|
| `feat` | something a user can now do: an item metadata, a property, a newer praguec |
| `fix` | wrong output or a wrong diagnostic, made right |
| `perf` | faster or smaller, same output |
| `refactor` | restructured, same behaviour |
| `docs` | README, ADRs only |
| `test` | tests only |
| `ci`, `chore` | workflows, tooling, housekeeping |

`docs`, `test`, `ci` and `chore` are left out of the release notes.

## Scopes

The part of Prague.Tools the change is in: `targets` (props and targets),
`remote` (fetching, the cache, prague.lock), `generate` (running praguec,
output), `praguec` (the bundled compiler pin), `sample`, `release`. Leave it
off when the change spans several.

## Breaking changes

Mark them with `!` after the type, a `BREAKING CHANGE:` footer, or both. For
Prague.Tools, breaking means an item metadata or property is removed or
renamed, a default moves (the output directory, the lock file, the cache), or
the bundled praguec makes a breaking change of its own. It still releases as
the next N; the `!` puts it under "Breaking changes" in the notes.

## Examples

```
feat(praguec): bundle praguec 0.2.0
fix(remote): resolve an annotated tag to its commit, not the tag object
feat(targets)!: PragueOutputDir replaces GeneratedOutput

BREAKING CHANGE: rename the property in your project.
docs: the prague.lock section of the README
ci(release): attest the package
```

## Releases

The full flow is in the README under Releasing. Whoever runs a release ticks
`prerelease` for one of our own candidates, or leaves it off; the numbers
follow from `praguec.version` and the tags.
