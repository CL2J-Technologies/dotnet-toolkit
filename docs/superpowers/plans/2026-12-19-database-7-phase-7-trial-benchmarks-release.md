# cl2j.Database 7.0, phase 7: migration trial, benchmarks, release

Spec: `docs/superpowers/specs/2026-12-10-database-7-design.md`, section 8, step 7.

## Order

1. **Migration trial**, in parallel, one session per application (application A and application B).
   This step goes first because a gap it finds can change the library, and that would make the
   benchmarks stale.
2. **Fixes found by the trial**, if any, in their own PRs into `release/7.0.0`.
3. **Benchmarks**, alone on the machine so the figures are not skewed by other work: against the
   published 6.7.0, with the default job. Then refresh `benchmarks/README.md` and the
   `cl2j.Database/README.md` tables.
4. **Release state for the owner's approval**: the issues closed, the PRs merged, the breaking
   changes, the benchmark results and the outcome of the trial. The release PR
   (`release/7.0.0` → `main`, version 7.0.0) is opened only after that approval and a separate go.

## Migration trial, per application

- Work in a worktree of the application, on a local branch `trial/cl2j-database-7`. Nothing is
  pushed, and the owner's working copy is not touched.
- Pack cl2j.Database and its providers from `release/7.0.0` as `7.0.0-trial.1` into a local folder,
  in WSL. Reference them through a `NuGet.config` local source in the trial worktree only.
- Migrate following `cl2j.Database/docs/migrating-to-7.md` only. Every place the guide is wrong,
  unclear or silent is a finding.
- Build and run the application's tests, in WSL where Smart App Control blocks the build.
- Report:
  - the real effort, set against the spec's estimate;
  - each finding: a library gap, a guide gap or a behaviour change, with file and line in the
    application;
  - what the application could drop thanks to 7.0 (for example hand-written INSERTs or
    `SqlAnsi.Key`);
  - the test results.
- Never put application names or code in dotnet-toolkit issues or PRs. A library gap becomes an
  issue in neutral terms.

## Done

The trial reports are in, the fixes are merged, the benchmarks are refreshed, and the owner has
approved the release state.
