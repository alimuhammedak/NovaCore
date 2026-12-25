# Security policy

## Supported versions

Security fixes go into the latest release of the `BMD.NovaCore.*` packages and the `dotnet new novacore` template.
Earlier versions get none: update to the latest one ([CHANGELOG.md](CHANGELOG.md) lists the breaking changes).

A generated project's code is its own. A fix in the template doesn't reach it; a fix in the packages does, with a package
update.

## Reporting a vulnerability

Please don't describe a vulnerability in a public issue, pull request or discussion.

Report it on GitHub: the repository's **Security** tab, then **Report a vulnerability**. If the button isn't there, open an
issue that only asks for a private way to report, without any detail of the problem.

A useful report says:

- the package and its version, or the template options the project was generated with;
- what an attacker can do, and what they need for it (an account, a role, a position on the network);
- the steps or a small project that show it.

One person maintains NovaCore, so there is no promised response time. A confirmed vulnerability is fixed in a new release
and described in its changelog, with credit if you want it.

A vulnerability in a dependency (ASP.NET Core, EF Core, OpenIddict and so on) belongs to that project. Report it here only
if the way NovaCore uses the dependency is the cause.
