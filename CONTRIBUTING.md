# Contributing

## Language

**Everything written in this repository is in English.** That covers:

- Source code — identifiers, comments, XML documentation, test names
- Documentation — `README.md`, everything under `docs/`, this file
- Commit messages — subject and body
- Pull requests — titles and descriptions
- Issues — titles, bodies, and comments

The repository is public and its packages are published to NuGet.org. A consumer reading an
exception message, an XML doc tooltip, or an issue thread should not need a second language to
follow it.

### Existing French comments

The translation sweep is done: no French comments remain in the codebase, so new code and edits
follow the English-only rule with nothing left to translate. If you come across one that was missed,
translate it as part of your change, or in a pull request of its own if it is more than a line or
two, so it does not bury a behaviour change.

## Layout

Every library lives in a **domain folder** named after the package family, and so do its tests:

```
cl2j.Tooling/
  README.md                 package README, shared by everything in the folder
  cl2j.Tooling/             the library (cl2j.Tooling.csproj)
  cl2j.Tooling.Tests/       its unit tests
cl2j.Database/
  cl2j.Database/            the library
  cl2j.Database.SqlServer/  a provider of the same family
  cl2j.Database.Tests/
  cl2j.Database.IntegrationTests/
```

A test project goes in the domain folder of the library it tests, never at the repository root.
Per-family settings (a version, CI path filters) can then cover a family's packages and its tests
together. A single top-level `tests/` folder was considered and rejected for that reason.

`benchmarks/` and `Samples/` hold the projects that are not packages. They are in
`dotnet-toolkit.slnx` as well, so CI keeps them compiling.

## Warnings are errors

`TreatWarningsAsErrors` is on for every project, tests included, and `AnalysisLevel` is pinned in
`Directory.Build.props`. Fix a warning where it is raised. If a rule genuinely does not fit one
line, suppress it at that line with the reason beside it; do not add a `NoWarn` to a project.

Pinning `AnalysisLevel` means a new SDK cannot add rules and break the build on its own. The cost is
that picking up newer rules is a deliberate bump of that number, in a pull request of its own.

## Tests

New behaviour and bug fixes come with tests, and the test is written before the fix. A test written
afterwards passes immediately, which proves that it runs — not that it would have caught anything.

For a bug, run the new test against the unfixed code and see it fail for the reason the bug
describes; then fix, and see the whole suite pass. The pull request says what failed before.

Every line a change adds or modifies is covered, 100%, in every library. Code the change does not
touch is left as it is, and a gap it already had gets an issue of its own (see
[Coverage](#coverage)).

Every project must be registered in `dotnet-toolkit.slnx`. A test project outside the solution is
never built and never run — `cl2j.Scripting.Tests` and `cl2j.FileStorage.Tests` were in exactly
that state and had never executed in CI.

### The public API of the Database packages is pinned

`cl2j.Database.Tests/PublicApi` holds one list per package (`cl2j.Database.api.txt`,
`cl2j.Database.SqlServer.api.txt`, `cl2j.Database.MySql.api.txt`,
`cl2j.Database.PostgreSql.api.txt`, `cl2j.Database.SqlServer.Maintenance.api.txt`): every public type and every public or protected member, one
line each, with modifiers, parameters, default values and nullable annotations.
`PublicApiInventoryTests` fails when a package no longer matches its list, and prints the lines
that are new (`+`) and gone (`-`).

A change that alters the public API, on purpose, regenerates the lists in the same pull request:

```
CL2J_UPDATE_PUBLIC_API=1 dotnet test cl2j.Database/cl2j.Database.Tests -c Release --filter "FullyQualifiedName~PublicApiInventoryTests"
```

then runs the tests again without the variable, and commits the lists. Their diff is the API change,
and it is reviewed in the pull request like code: a line that changes without being meant to is a
break for whoever calls it. The lists use `\n` line endings and an ordinal sort, so Windows and
Linux produce the same files.

### The documentation samples of the Database packages are generated

Every C# fence of `cl2j.Database/docs` and of the Database package READMEs is preceded by
`<!-- compiled: Name -->` and is compiled, and most are run. The samples in the `//<generated pages>`
regions of the `DocumentationSamplesTests.cs` files are written from the pages. After a change to a
fence, at the root of the repository:

```
node .github/scripts/generate-doc-samples.mjs
```

and commit what it wrote. Do not edit a region by hand. A sample written by hand, outside the regions,
is left to its author: change it with its page.

What a sample states is checked. A printed result, `Console.WriteLine(x); // expected`, is compared
with what the sample prints and needs nothing more. Any other result (`// 3`, `// null`, `// throws`)
has its assertion in `cl2j.Database/documentation-statements.txt`, which the generator writes into the
sample; the header of that file says how. A new statement is not detected: add its entry with it. A
reworded or removed one makes the generator fail until its entry follows.

### Integration tests need Docker

`cl2j.Database.IntegrationTests` starts a real SQL Server in a container, through Testcontainers.
`dotnet test` on the solution therefore needs Docker running. Install Docker Desktop and it works
with no further configuration; the CI runner already has it.

Those tests **fail** rather than skip when Docker is unavailable, on purpose. A skipped test reads
as a passing one in a summary line, and the skip becomes permanent — which is how a suite ends up
green without having exercised anything.

They exist because everything in `cl2j.Database.Tests` stops at the text of a statement. The
operations of a database, its table views and its sessions, and the whole of `DbReaderExtensions`,
are only reachable with a server.

## CI

`ci.yml` builds and tests every pull request on `ubuntu-latest`, and is a required check on
`main`: a red branch cannot merge.

That check is the point of the workflow, not a formality. It was added in September 2026 because
`publish.yml` triggered only on push to `main`, so the first run that ever compiled a branch was
the run that published it to NuGet.org — a failure arrived after the merge, during a release.

Linux is deliberate. `cl2j.Image` shipped for fifteen months unable to produce a single thumbnail
off Windows, and nothing ever built it on Linux to notice.

### Coverage

`ci.yml` measures line coverage on every pull request, with the collector bundled in
`Microsoft.NET.Test.Sdk` (`--collect:"Code Coverage;Format=cobertura"`). It writes one merged
Cobertura report, uploaded as the `coverage-cobertura` artifact, and a per-package table into the
job summary. Only the `cl2j.*` library assemblies are counted: no test project, nothing third party.
A line counts when any test project ran it, and the integration tests count, so the number is only
comparable where Docker is available. Generated source under an `obj/` directory (the output of
`[GeneratedRegex]`, for instance) is skipped: nobody wrote those lines, so no test of ours can be
asked to cover them.

Each package has a **floor** in `.github/coverage/floors.json`. Every package reached 100 (#107),
so one uncovered line fails the job, which names it; a line that runs only when a race goes one way
needs a test that decides the order. `.github/coverage/check-coverage.mjs` fails the job when a
package falls under its floor, when a floor names a package that was not reported, and when a
package has no floor; its own tests are in `check-coverage.test.mjs` (`node --test`). To see the
numbers locally, run `dotnet test dotnet-toolkit.slnx -c Release
--collect:"Code Coverage;Format=cobertura" --results-directory ./coverage`, then
`node .github/coverage/check-coverage.mjs ./coverage --print`. Do not use
`--collect:"XPlat Code Coverage"`: that is the coverlet collector, no test project references it,
and it produces nothing without saying so.

**The target is 100% for every package.** New and modified lines reach it in the pull request that
brings them. Lines that were uncovered before are left alone and tracked by issues under the
coverage Feature; a line that cannot be reached is simplified away, or listed in the pull request
with the reason.

**The rule is a ratchet.** Raise a floor in the pull request that raises the number, not as a target
to reach later. Never lower one to make a build pass: if coverage fell, add the tests that bring it
back. A threshold that only ever moves with the code stays honest; one nobody meets gets lowered or
ignored.

**Coverage says which lines ran, not whether the assertions are any good.** A package
also scores for code that another suite merely runs: the `cl2j.Database` tests execute
`cl2j.Tooling` helpers, which counts those lines whether or not anything asserts how they behave. A floor stops ground being lost; it does not find defects. Those come from tests that
assert something new, and a high number is not a reason to skip writing one.

## Versioning

**There are two version lines.** Every package publishes the toolkit version, held in `<Version>` in
`Directory.Build.props` at the repository root, except the Database family, which has its own in
`cl2j.Database/Directory.Build.props`:

| Line | Packages | Held in |
|---|---|---|
| Toolkit | the eleven other packages | `Directory.Build.props` (root) |
| Database family | `cl2j.Database`, `.SqlServer`, `.MySql`, `.PostgreSql`, `.SqlServer.Maintenance` | `cl2j.Database/Directory.Build.props` |

The toolkit line is 7.1.0 and the Database family 7.1.0 for that release. To release: bump the
number of each line that changed, commit to `main`, and the workflow publishes. `--skip-duplicate`
makes a family number that did not move a no-op, so a toolkit-only release does not republish the
Database packages.

**No `.csproj` declares its own `<Version>`.** A local override is not a shortcut, it is the bug —
see below. The family file is not an override: it sets one number for the whole family, so the
packages inside it still cannot drift from each other.

### The dependency rule

`cl2j.Database` references `cl2j.Tooling`, and `dotnet pack` pins it at the version it carries when
the Database packages are packed. **A change to `cl2j.Tooling` therefore also bumps the Database
family version, by at least a patch.** Without that, the Database packages keep resolving the old
dependency — the stale floor described below. (`cl2j.Scripting` was the second such dependency
until 6.7.0, when the row readers stopped compiling at run time.)

`ci.yml` enforces this on pull requests into `main`
(`.github/scripts/check-database-version.sh`): if a file under `cl2j.Tooling/cl2j.Tooling` changed
and the family version did not, the job fails. It does not run on pull requests into a release
branch, where the family number is settled in the release PR.
It only compares the family number with the base branch's; it cannot know whether the bump is the
right size, which stays the reviewer's call.

### Releases

Every version has a GitHub release, and nobody creates it by hand: after `publish.yml` has pushed
the packages to NuGet.org, its `release` job creates the tag `v<version>` on the published commit
and the release, titled `<version>`.

**One tag covers both lines.** The version of a release is the higher of the two. A release
therefore raises that number: a bump of the lower line alone, which stays at or under it, finds the
tag already there and creates nothing.

**The notes are `docs/releases/<version>.md`**, in English, written in the release pull request and
reviewed with it. They are for the people who use the packages:

- what is new;
- breaking changes;
- bugs fixed;
- known issues.

Their links point to the tag (`.../blob/v<version>/...`), not to a branch, so that they still show
that version later. Internal checks (test runs, coverage, review results) stay in the pull request.

To make a release:

1. Bump `<Version>` in each line that changed.
2. Write `docs/releases/<version>.md`. `ci.yml` fails a pull request into `main` whose version has
   no tag and no notes, or empty ones.
3. Merge into `main`. `publish.yml` publishes, then creates the tag and the release.

If the `release` job fails, run the failed job again before anything else is merged into `main`:
a later run would put the tag on its own commit. A merge that brings no new version, and a run
started again once the release exists, create nothing.

`.github/scripts/release-notes.mjs` makes these decisions; its tests are in
`release-notes.test.mjs` (`node --test`).

### Why shared, and not per package

`dotnet pack` turns each `ProjectReference` into a `PackageReference` at the referenced project's
version. A package that is not republished therefore keeps pointing at whatever its dependency was
on the day it was last packed.

The repository ran on per-package versions for a while, and that is exactly what happened:
`cl2j.Logging` 2.0.0 kept depending on `cl2j.FileStorage` **2.0.0** while 2.2.0 was out — two
fixes behind, both of them data-loss bugs, with nothing anywhere to signal it. A consumer that
referenced `cl2j.Logging` and did the obvious thing silently got the broken version. Four packages
were in that state before anyone looked. See issue #17.

Publishing everything together means those floors are always current. That is the point of the
scheme, not a side effect of it.

### The cost, accepted knowingly

A package that did not change still gets a new number. The version therefore says *which release a
package belongs to*, not *what changed inside it* — a consumer cannot read semver meaning into a
bump of a package that was merely carried along.

Do not "fix" this by giving one package its own version. That reintroduces the stale floors, and
it does so silently, which is the part that makes it expensive.

### Choosing the number

A breaking API change anywhere in the repository makes the shared bump a major one. Removing a
member from a published interface is breaking, even when the only implementation here is internal.

The number must exceed every version already published, for every package. `--skip-duplicate` in
the workflow means a number that already exists on NuGet.org is skipped in silence rather than
failing, so a too-low number does not publish and does not complain either.

## Security

Do not open a public issue for a vulnerability. Use
[Security Advisories](https://github.com/CL2J-Technologies/dotnet-toolkit/security/advisories/new)
so the fix can ship before the mechanism is described publicly. See [SECURITY.md](SECURITY.md).
