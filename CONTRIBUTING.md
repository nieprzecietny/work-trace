# Contributing to WorkTrace

Thank you for looking into the code. A few rules keep the project buildable, private by design and
dual-licensable.

## Build and test

```
dotnet build WorkTrace.sln -v q --nologo
dotnet test WorkTrace.sln --nologo --filter "Category!=Live"
dotnet test tests/WorkTrace.E2E.Tests --nologo        # dashboard in headless Edge against --demo; build first
```

- Warnings are errors; the build stays at zero warnings.
- Interface text is Polish; code, comments, identifiers and documentation are English.
- [docs/design.md](docs/design.md) is the specification. A change in behaviour changes that document in the
  same commit.
- A change comes with a test that would fail without it. Tests named `Live` touch the real desktop or start a
  browser and are excluded from the default run.

## Privacy rules for development

WorkTrace reads window titles, addresses, hosts and paths. While you develop it, it is your own desktop it
reads, and a bug report or a test fixture is an easy place to leak it.

- Tests and examples use synthetic data only: invented clients (`acme`, `globex`, `initech`), invented hosts
  under `.example`, invented paths.
- Never paste real window titles, URLs, hosts, paths or command lines into issues, pull requests, tests or log
  output. `WorkTrace.Diag` prints counts, process names and attribute keys for exactly this reason.
- To check a collector end to end, open your own fixture window whose title contains the marker `WTFIXTURE` and
  run `WorkTrace.Diag --fixture WTFIXTURE`: only signals containing the marker are printed in full.
- Check the dashboard in demo mode (`--demo`, synthetic data), not on your real database.
- No code may log titles, URLs, paths, hosts or command lines, at any log level.
- New ways for data to leave the machine are not accepted. The MCP endpoint is the one exception; a new tool
  there must follow the rules in section 7 of the design document.

## License of contributions

WorkTrace is published under the [GNU Affero General Public License, version 3](LICENSE) and is also offered
under a commercial license ([COMMERCIAL.md](COMMERCIAL.md)). By submitting a contribution you confirm that:

1. it is your own work, or you have the right to submit it;
2. you license it to everyone under the AGPL-3.0; and
3. you grant the project owner a perpetual, worldwide, royalty-free right to license it under other terms as
   well, including commercial ones.

Point 3 is what keeps dual licensing possible. If you cannot agree to it, say so in the pull request and the
change will be discussed before anything is merged.

Third-party code may be added only under a permissive license: MIT, BSD, Apache-2.0 or similar. Code under the
GPL or AGPL from other authors would be compatible with the open-source license but could not be offered under
the commercial one, so it is not accepted.
