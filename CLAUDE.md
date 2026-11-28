# Prague.Tools

The Grpc.Tools of praguec: a NuGet package that compiles `.prague` schemas to C#
before `csc`, with the praguec binaries inside. Why it is shaped this way:
`docs/adr/0001-praguec-ships-inside-the-nuget-package.md`.

## Commits

Conventional Commits; the release workflow derives the version from them. See
`docs/agents/commits.md`.

## Code

C# follows the house style (tabs width 2, file-scoped namespaces with usings
inside, K&R braces). The task assembly targets netstandard2.0 so Visual
Studio's MSBuild loads it: no ArgumentList, no System.Text.Json.

## Build loop

    scripts/fetch-praguec.sh                 # binaries into artifacts/, once per pin
    MSBUILDDISABLENODEREUSE=1 dotnet test tests/Prague.Tools.Tests

Keep node reuse off while changing the task: a reused MSBuild node keeps the old
`Prague.Tools.Tasks.dll` loaded and builds with it.
