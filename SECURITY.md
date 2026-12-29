# Security policy

## Supported versions

Security fixes go into the latest published version of the packages. Earlier versions do not
receive them: update to the latest one.

| Version | Security fixes |
|---|---|
| Latest 7.x | Yes |
| 6.x and earlier | No |

Moving from 6.x is described in the
[migration guide](cl2j.Database/docs/migrating-to-7.md).

## Reporting a vulnerability

**Do not open a public issue.** Use
[Report a vulnerability](https://github.com/CL2J-Technologies/dotnet-toolkit/security/advisories/new):
the report is private, between you and the maintainers.

Please include:

- the package and its version, and the database server when it matters;
- what an attacker can do, and what they need for it;
- the smallest code that shows the problem.

The fix is developed in private and published first. The advisory follows, with the versions
affected and the one that fixes them, and credits you unless you would rather not be named.

A vulnerability in a dependency, a database driver for example, goes to that project. Tell us too
when a version of ours keeps you from using the fixed one.

Published advisories are
[listed here](https://github.com/CL2J-Technologies/dotnet-toolkit/security/advisories?state=published).
