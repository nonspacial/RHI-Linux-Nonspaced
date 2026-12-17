# Which tests stay

The rules for RHI Linux's test suite. They follow T3 Code's testing guide (`docs/internals/15_testing.md` in that
repo) and the owner's test rules of 2026-11-27, adapted to a .NET desktop app. A suite this size is a cost: every
test is code to read, keep compiling and wait for. A test has to earn its place.

## Two kinds of test

- **Regression test.** It guards a rule that must keep holding as the code grows. It stays until a better test extends
  or replaces it.
- **Proof test.** It shows the code just written works. It is evidence for the pull request: shown failing, then
  passing, and recorded in the PR. At merge into the release branch it is folded into a regression test or dropped.
  The untrimmed branch is kept under a `ref/…` branch so nothing is lost from history.

"I wrote this code, so it gets a test" is not a reason to keep a test. Zero new tests is a normal outcome for a
narrow fix.

## The keep bar

A test stays only when **both** are true:

1. **It catches a realistic regression that nothing else catches.** Not the compiler, nullable analysis, the Roslyn
   analyzers in `src/RHI.Analyzers`, Avalonia's compiled bindings, or a test that is already kept. Check that last one
   by breaking the behaviour, not by reading.
2. **Something real is lost if it breaks.** A user would hit it and we would ship a hotfix, **or** it guards a
   high-consequence area:
   - the user's game folders: deploy, update, undo and uninstall never delete or overwrite a file RHI did not place,
     and always leave the game launchable;
   - RHI's own records: the library, ledgers, deployment journals, backups and settings files are never lost or
     corrupted, and every persisted format (including older ones) still loads;
   - crash safety: an interrupted deploy or update recovers on the next start;
   - download trust: hashes, signatures, allowed hosts, archive extraction bounds and path escapes (`download-trust.md`);
   - wire contracts: the `rhi-cli` command line, its MCP server and the control socket;
   - Steam/launcher integration that writes outside RHI's own folders (launch options, `localconfig.vdf`, shortcuts);
   - no process, file, temp folder or mount left behind.

The rule the test guards must fit in one sentence that does not mention the change, wave, ticket, review round or
upstream version that added it. If the test's name or summary can only be explained by its history, it is a proof test.

### Always kept

- A test that reproduces a bug a person hit: the owner's hands-on test, a GitHub or Forgejo report, or a reproduction
  against the real thing (a real game folder, a real Proton prefix, a real release asset). Its summary names the bug.
  Keep the one test at the lowest layer that failed, not one per layer.

### Leave out

- What the type system, nullable analysis or the compiler already guarantees: constructor defaults, property
  round-trips, enum membership, "the record has these fields".
- Mirrors of the implementation: a test that re-types a constant table, a string list or a dictionary and asserts it
  equals the source; a test that asserts a mock or fake was called the way the code calls it.
- UI cosmetics: order, spacing, widths, alignment, colours, glyphs, wording, tooltip text, which panel a control sits
  in, copy parity with upstream's text. These are proved with before/after screenshots in the PR. An owner-reported
  UI bug keeps one test only when the rule is behavioural (a control can be reached, a value is saved, a dialog
  cannot strand the user), never a pixel or a string.
  Text that tells the user where to go is behaviour, not wording: a check that every "Settings › …" path in the
  language files leads to a real section and card (`SettingsPathsTests`) stays, because a wrong path strands the user.
- Translations: per-key wording checks. One suite guards the language files as a whole (every key present, every
  placeholder valid, no file can break the app); individual strings are not tested.
- Upstream parity pins: tests that pin "upstream RHI does X" for bugs that never existed here, or copy upstream's
  values into a test. Parity is checked by reading upstream during the port, not by tests.
- Exotic edges: rare Unicode or encodings, symlink swaps with a harmless outcome, multi-way races with a harmless
  fallback, a reviewer's inferred bug nobody reproduced.
- Redundant `[InlineData]` rows that take the same branch as a kept row. Keep one row per distinct branch or boundary.
- The same rule tested at several layers (service, view model, view) or through several callers of one shared helper.
  Keep the lowest layer that fails, and one representative caller.
- Smoke tests that only show something does not throw.
- Tests that read the repository's source text (`.cs`, `.axaml`, `.csproj`) to check how code is written. If the rule
  matters, it becomes an analyzer diagnostic or a build property (below). If it does not, it is deleted.

## Stand-ins have to prove themselves

A fake `HttpMessageHandler`, a fake GitHub, a scripted process or a fake file system tests an assumption about the
real thing. A stand-in test stays when the fake replays a recorded real response (`Fixtures/`) or when the real thing
was seen to behave the way the fake says (name the proof beside the test). Otherwise it does not merge.

## Rules that are lint, not tests

A rule about how code is written is checked at build time, where it costs nothing to run and fails on the line that
breaks it. `src/RHI.Analyzers` holds RHI's Roslyn analyzers; `validate.sh` builds with warnings as errors, so every
diagnostic below fails the release gate.

| Id | Rule | Where |
| --- | --- | --- |
| `RHI0003` | A skipped test (`Skip = …`) names its tracking issue: `Skip = "#123 why"`. | tests |
| `RHI0004` | Tests find repository files only through `RepoFiles`. Reading source text is the exception; the few tests that still do read product inputs (language files, packaging scripts) or a catalogue no analyzer sees whole. | tests |
| `RHI0010` | Deployment code (`RHI.Platform.Linux/Deployment`) never calls `File.Copy/Move/Replace/WriteAll*/AppendAll*` or `FileInfo.CopyTo/MoveTo`; it writes through the toolkit. | Platform.Linux |
| `RHI0011` | Recursive directory walks go through `SafeFileEnumeration` (`SearchOption.AllDirectories` and `RecurseSubdirectories = true` follow a prefix's `z:` link to `/`). | all src |
| `RHI0012` | Only `UiExceptionGuard` subscribes to `UnhandledException` / `UnobservedTaskException`. | all src |
| `RHI0013` | The desktop app never writes to `Debug`; recovered failures go to the app log. | Desktop |
| `RHI0014` | No XDG folder is joined with `"rhi-linux"` outside `RhiDataLocation` (self-contained mode). | all src |
| `RHI0015` | The INI batch services never block on a task (`Wait`, `Result`, `GetResult`). | Platform.Linux |
| `RHI0016` | Production code writes `ReShade.ini` through `ReShadeIniManager.Apply(game, …)`, never the game-less overload. | all src |
| `RHI0017` | Game bitness comes from `GameArchitecture.Of`: no header read of the game's exe and no bare `ForcedArchitecture` fallback elsewhere. | all src |
| `RHI0018` | The desktop app never passes translated text to `string.Format`; the fallback-aware formatters don't throw on a bad translation. | Desktop |

The rules live in `src/RHI.Analyzers` and every project loads them (`Directory.Build.props`). They check symbols and
syntax, never the file system, so aliases, `using static` and line breaks can't hide a call. Each fails the build as an
error; `validate.sh` already builds with warnings as errors.

Planned, not yet enforced (#414): `RHI0001`, tests never wait on real time (`Thread.Sleep`, constant `Task.Delay`,
polling loops; await the task, the `TaskCompletionSource` or the event that marks the milestone), and `RHI0002`, tests
never assert on elapsed wall-clock time (`Stopwatch`; inject a `TimeProvider`). About 300 waits need converting first.

## Shape

- **Extend before you add.** When a test or a table already covers the behaviour, add a row or an assertion there.
  Almost never add a new test file for one fix.
- **One suite per feature.** A feature's tests live in one class (partial files only when it is long). Partial files
  named after review rounds, waves or follow-ups (`*.FollowUp.cs`, `*.FinalReview.cs`, `*.W11Int.cs`) are folded into
  the feature's suite or dropped.
- **Scenarios over single edges.** One test that walks a user's journey and checks the rules along the way is worth
  more than ten single-edge tests. A failing scenario still says which rule broke.
- **Through the public seam.** Test a service method, a view model command or a rendered view, not private state,
  call order or timing.

## In review

A reviewer who asks for a test names the realistic future regression and why existing checks miss it. Never ask for
tests for exotic edges, cosmetic changes or optional nits. Flag any new test that fails these rules and name the fix:
delete it, fold it into a named test, keep one layer, or move the rule into an analyzer.

## For every change

1. Prove the fix red, then green, and put that evidence in the PR.
2. Sort each new or changed test: **keep** (which reason above), **fold** (into which test), **lint** (which rule) or
   **drop** (proof only), with one line of reason.
3. The trim happens once, at merge into the release branch, after a `ref/…` branch keeps the untrimmed commit.
