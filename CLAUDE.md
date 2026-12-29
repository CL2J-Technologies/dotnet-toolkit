# dotnet-toolkit

## Language — English only

Write **everything** in English: code, identifiers, comments, XML documentation, test names,
documentation files, commit messages, pull request titles and descriptions, issue titles and
bodies.

This holds even when the conversation is in French, and even when the surrounding file already
contains French comments. Parts of this codebase predate the rule; match the rule, not the
neighbouring lines.

When you edit a method whose comments are in French, translate them as part of that change. A
deliberate sweep is fine too, but give it its own pull request — mixed into a behaviour change it
buries the part a reviewer needs to read.

## Tests — fundamental rules

They apply to every library of the toolkit and to every change.

1. **The test comes first.** For a bug: write the test, run it, see it fail for the reason the bug
   describes, then fix, then see the whole suite pass. For new behaviour: the same, against the
   missing behaviour. Report the failure seen before the fix in the pull request.
2. **Every line a change adds or modifies is covered, 100%.** A pull request never lowers the
   coverage of a package.
3. **Code the change does not touch is left as it is,** even below 100%. An existing gap gets an
   issue (`Backlog Item`) to bring it to 100%, not a fix mixed into an unrelated change.
4. A line that truly cannot be reached is simplified away, or listed in the pull request with the
   reason and followed by an issue. A fragile test is not a way to reach 100%.

## Issues

- Every issue has a type: `Feature`, `Bug`, `Backlog Item` or `Idea`.
- Every `Bug` and `Backlog Item` has a parent of type `Feature`, set at creation:
  `gh issue create --title "..." --body-file body.md --type "Bug" --parent <feature number>`.
  An issue without a parent is incomplete.
- Every issue, whatever its type, has a priority: `Urgent`, `High`, `Medium` or `Low`, set when it
  is created. `Priority` is an issue field of the organization, which `gh issue create` cannot set:
  use the GraphQL mutation `setIssueFieldValue`. An issue without a priority is incomplete.
- Only a Feature can be a parent. Features and Ideas need no parent. A Bug or Backlog Item never
  has sub-issues.
- Pick the Feature of the area touched, not the one of the current task. List them with
  `gh issue list --search "type:Feature state:open"`. When unsure, ask.
- PRs and commits use `Refs #n`, never `Closes`, `Fixes` or `Resolves`.
- The board is project 5, statuses `Todo` / `In Progress` / `Done`. An issue moves to
  `In Progress` when work on it starts, its parent Feature with it, and is closed and set to
  `Done` after the merge.

See [CONTRIBUTING.md](CONTRIBUTING.md) for the full conventions — tests, versioning, and security
reporting.
