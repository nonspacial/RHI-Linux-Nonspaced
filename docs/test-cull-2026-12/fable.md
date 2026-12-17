# Test-cull sweep: fable

Whole suite, patterns A to D. Findings are in `fable.tsv` (1,873 lines). All 724 files are in `fable.progress`.

## Counts

| Verdict | Lines | What it covers |
| --- | --- | --- |
| `drop` | 929 | single tests, about 1,235 test cases with their rows |
| `file-drop` | 84 | 84 files, 10,859 lines, 273 facts, 119 theories with 350 rows, plus about 550 `MemberData` cases |
| `rows` | 354 | theories that keep one row per branch |
| `fold` | 284 | one assertion or row moves into a named test, or a history-named file merges into its feature suite |
| `fix-wait` | 168 | every real wait and elapsed-time assert, one line per test or helper |
| `lint` | 54 | 21 source-text or reflection tests, and 33 per-service cancel tests that wait on RHI0017 |

By reason: COSMETIC 442, ROWS 339, DUP 213, LAYER 129, UPSTREAM-PIN 107, MIRROR 97, I18N 83, EXOTIC 82, HISTORY 69,
SOURCE-TEXT 48, TYPES 46, INFERRED 29, STANDIN 15, SMOKE 7.

## How far to trust each part

- **Pattern A (source text, waits):** every one of the 35 files was opened and the test body read. The wait list was
  built mechanically from the source and covers all of it.
- **History-named files (60) and the localisation, settings, layout and parity suites:** names and summaries read for
  every test, bodies where the verdict turned on them.
- **The other 520 files:** judged from test names, row counts and the commit that added the file. I did not read most
  bodies. A `DUP` or `LAYER` cover is a named test that exists (checked by script) and that I judge covers the rule
  from its name. None was checked by breaking the code. Treat those 342 lines as leads to verify.
- No named cover is itself marked `drop` or sits in a `file-drop` file (checked by script).

## Lint rules proposed

Ids from RHI0005. "Replaces" names the tests in the TSV.

| Id | Checks | Project | Replaces |
| --- | --- | --- | --- |
| RHI0005 | A `Path.Combine` whose first argument is `LinuxPaths.RhiConfig/RhiData/RhiState` or a `ConfigRoot/DataRoot` property, with literal parts, must match a path in `BackupStores.Included` or `Excluded` (list passed as an AdditionalFile). | Core, Platform.Linux, Desktop | `BackupRestoreTests.Catalogue_ClassifiesEveryStoreTheSourceBuilds` |
| RHI0006 | In `.axaml` (AdditionalFiles): `Foreground`, `Background`, `BorderBrush`, `Fill`, `Stroke`, `SelectionBrush` may not hold a `#` literal or a named colour other than `Transparent`. Optional: it is a cosmetic policy. | Desktop | half of `ColourThemeTests.EveryResourceTheViewsUse…` |
| RHI0007 or BannedSymbols | `File.Copy/Move/Replace/WriteAll*/AppendAll*` and `FileInfo.CopyTo/MoveTo` are banned in namespace `RHI.Platform.Linux.Deployment`. Symbol based, so aliases and `using static` need no extra rule. | Platform.Linux | `DeploymentRawWriteContractTests` (whole file) |
| RHI0008 | The literal `"rhi-linux"` as an argument of `Path.Combine` or `Path.Join` outside type `RhiDataLocation`. | all src | `DataLocationTests.EveryRhiFilePath_StartsFromTheDataLocation` |
| RHI0009 | `Exception.Message` (or an interpolated exception) used outside an argument of `Present`/`ErrorLineText`, `AppLog`, `Log.TryWrite` (Desktop), or of a `log`/`_log`/`DiagnosticLog` delegate (Cli, CliProtocol). | Desktop, Cli, CliProtocol | both source greps in `ErrorPresentationTests` |
| RHI0010 | `Task.Wait()`, `Task.Result`, `GetAwaiter().GetResult()` inside `UserIniService`, `RenoDxPeakNits`, `ReShadePresetService`, `LumaSettingsService`. | Platform.Linux | `IniBatchContractTests` (whole file) |
| RHI0011 | `PeArchitectureDetector.Detect*` and reads of the game's bitness override outside `GameArchitecture` and `DetectionHelpers`. | all src | `GameArchitectureTests.EveryBitnessReadOfTheGame_GoesThroughTheResolver` |
| RHI0012 | `string.Format` whose format argument is a call of `UiLocalizationService.Text/TextFor/T/TF`. | Desktop | `LanguageSafetyTests.NoDesktopCode_FormatsTranslatedTextWithStringFormat` |
| RHI0013 | In `RHI.Desktop.ViewModels`: `Save/Set/Reset` on a field whose type name ends in `Store`, outside a lambda passed to `TryPersist`. | Desktop | `LibraryStateSessionTests.EveryViewModelStoreSave_GoesThroughTryPersist`, and it makes six `UiExceptionHandlingTests.*ReadOnly*` callers redundant |
| RHI0014 | The literal key passed to `UiLocalizationService.Text/T/TF/TextFor` and to `{l:T …}` in `.axaml` must exist in `Languages/en.json` (AdditionalFile). | Desktop | `LocalizationKeyUsageTests` (whole file) |
| RHI0015 | Journal and ledger are required constructor parameters of every journaling service (types, no analyzer), or: a journaling service created in `AppComposition` must pass the journal. | Desktop | `JournalWiringTests` |
| RHI0016 | Every per-game store built in `AppComposition` must be handed to the Repair-after-move stager, or the stores register themselves in their base constructor. | Desktop | `RepairStoreWiringTests` |
| RHI0017 | In `RHI.Platform.Linux.Deployment`: a `CancellationToken` parameter may not be passed to a file or registry write API, nor used after the first one, unless reassigned from `OperationCancellation.BeginWrites`. Better as a type: write entry points take a `WriteToken` only `BeginWrites` returns. | Platform.Linux | 33 `…CancelAfterTheFirstWrite…` tests across 20 services |
| RHI0018 | In `.axaml`: `{ReflectionBinding}` and `x:CompileBindings="False"`. | Desktop | `CompiledBindingsTests` (38 rows). The build already compiles bindings: `RHI.Desktop.csproj` line 7. |
| RHI0019 | In the test project: a test method name starting `[A-Z]\d+_`, `Review_`, `Probe\d`, `Council`, `W\d+`, `Pin\d+`, `FollowUp_`; a test class or partial file ending `Round\d`, `Review*`, `FollowUp`, `Correction`, `W\d+`. | Tests | keeps the history names from coming back; about 250 tests carry such a prefix today |

`BannedSymbols.txt` entries (no analyzer needed):

- Desktop: `System.Diagnostics.Debug.WriteLine/Write` (replaces `DesktopAppLogTests.DesktopCode_LogsRecoveredFailures…`);
  `Avalonia.Media.Color.Parse/TryParse/FromRgb/FromArgb/FromUInt32`, `Avalonia.Media.Colors`, `Avalonia.Media.Brushes`
  with `ThemeResources.cs` exempt (replaces `ColourThemeTests.NoCodeBuiltView_HoldsALiteralColour`).
- All src: `System.IO.SearchOption.AllDirectories`, `EnumerationOptions.RecurseSubdirectories` setter, with
  `SafeFileEnumeration.cs` exempt; `AppDomain.UnhandledException`, `TaskScheduler.UnobservedTaskException`,
  `Dispatcher.UnhandledException`, with `UiExceptionGuard.cs` exempt (replaces two `ReleaseContractTests`).
- Platform.Linux: the non-game overload of `ReShadeIniManager.Apply`, or make it private (replaces
  `ReShadeChannelTests.EveryReShadeIniWrite_GoesThroughTheGameOverload`).

Build properties and gate checks: `SupportedOSPlatform` in `Directory.Build.props`; the Avalonia version in a central
package pin (replaces `MiddleEllipsisTextPinTests`); no byte-order mark in shipped templates as a `validate.sh` check;
`install-user.sh` and `packaging/build-packages.sh` tests move to the packaging job (they copy repo scripts at run time).

## RHI0001 and RHI0002: what the waits look like

188 real waits, of which 168 lines after grouping by test:

- 59 polling loops (`for … await Task.Delay(25)`) in `WaitUntil`, `Settled`, `StartAsync` helpers. One completion
  task on `ViewModelFixture` ("analysis settled", "status is Ready") replaces most of them.
- 74 fixed delays that let something happen or not happen (50 ms to 2.5 s). Worst: `OverlayPauseTests` sleeps 2.5 s
  and 1.5 s for a watchdog; `DriverDisplaysPlatformTests` has twelve; `REFrameworkDeploymentServiceTests.FixtureZip…`
  sleeps 2.1 s to test its own zip helper (dropped).
- 27 `Stopwatch` asserts on elapsed time.
- 14 hang guards written `Task.WhenAny(x, Task.Delay(n))`. RHI0001 should allow `x.WaitAsync(TimeSpan)`.

RHI0002 as written would also flag about 40 `DateTime.UtcNow` reads that only build data (`InstalledAtUtc = …`,
`SetLastWriteTimeUtc(…AddDays(-30))`). Either scope it to comparisons and subtraction, or give the tests one fixed
clock constant.

## Patterns the rules miss

1. **A convention each service implements is not a shared helper.** "Keep one representative caller" fits a helper
   that does the work. It does not fit `BeginWrites` (132 call sites), `ManagedUpdateFileGuard` (called per service),
   the card-aware Neural Rendering lookup (#229) or `ProxylessRecordRemoval` (each service wraps it in 60 to 100 lines
   of its own). I first marked these as layer duplicates and took it back after reading `src`. The rule should say:
   when each caller must remember to do it, move it to a type or an analyzer, and keep the tests until then.
2. **Behaviour and wording in one test.** About 150 names end `…_AndSaysSo`, `…_AndTheLineSays…`, `…_NamesIt`. The
   first half is often a real rule. Those are `fold` with "keep X, drop the sentence". The rules should say to split.
3. **Language suffix tests inside feature suites.** About 60 tests named `PortugueseUi…`, `…InBothLanguages`,
   `Strings_ExistInBothLanguages`, plus the three `…MessageLocalizationTests` files with about 600 data-driven cases.
4. **Tests of the test harness.** `SimulatedDeathTests`, `UiThreadStandInTests`, regex-of-the-test theories in
   `DeploymentRawWriteContractTests` and `LocalizationTableTests`.
5. **Hand-written manifest JSON.** A dozen `Fetch…_Parses…` tests in `UpstreamRhiManifestServiceTests` and five more
   elsewhere mirror the parser. One recorded upstream manifest in `Fixtures/` would replace them.
6. **Tables tested against themselves.** Theories whose rows re-type a production table (proxy names, key maps,
   presets, GPU model names): MIRROR and ROWS at once.
7. **Counting calls.** About 20 tests assert how many reads, rebuilds or log lines happened.
8. **Per-operation crash tests.** Each `*.CommitPoint.cs` has one "crash at every ledger write" walk and several
   single-point tests it already includes. I kept the walk per operation and marked the single points `DUP`.

## Tests the rules would wrongly remove

These look like chaff by name or shape and are real guards. I left them, or kept one row.

- `GameEditDialogResultTests.SaveEdit_ReportsSuccessStructurally_InEitherLanguage`: reads as a language test; it is
  #78, a dialog that closed on translated text.
- `NeuralVersionPinSelectionTests.SelectingAGameWithPins_…`: reads as UI; it is #80, a saved pin dropped by ComboBox.
- `LanguageSafetyTests.AHostileTranslation_NeverThrows_OnTheFormatPaths`: reads as a smoke test; it is "no language
  file can break the app".
- `ManagedComponentKindTests.PersistedValues_StayAsReleasedAndAsWave14Saved`,
  `OptiScalerVersionIdentityTests.StoredValues_KeepTheirMeaning`, `OptionListsTests.OlderLabelsAndStoredTokens…`,
  `LibraryStateRelocationTests.NonSteamGame_OlderBuildsExactFolderKey_IsAdopted`: read as mirrors; they hold persisted
  formats.
- `CliCommandLineTests.EveryUpstreamCommandLine_…` and `CliReplyContractTests`: read as upstream parity; they are the
  wire contract.
- The history-named safety suites: `GameUninstallRound1` to `5`, `SafeModeRound1Tests`, `TuneDesktopTests` (S1 to
  S22), `DriverDisplaysPlatformTests` (S, R3, R4), `DeploymentCrashSafetyTests.Probe1` to `4`, `BackupRestoreTests`
  (S1 to S16), `SteamAppInfoShardTests` (S1 to S9). Rename and merge them; most tests in them stay.
- `XboxWriteGateTests`: 27 near-identical rows, but each theory is a different write path. Keep one row each.
- `ReShadeChannelTests.DxvkHdr_ListedSize_ReadsWhatTheHostToolsPrint` and
  `OptiPatcherProviderTests.ParseRelease_TheNovember2026RollingRelease…`: read as parser rows; they are recorded real
  output, which is what makes the stand-ins beside them acceptable.
- `TestIsolationGuardTests`: reads as a harness test; it keeps the suite out of the user's real folders.
- `Upstream288Pins.Pin288_Token_IsNotCarriedToCodeloadAfterARedirect`: an upstream pin by name; I found no other test
  for a token following a redirect, so it is `fold`, not `drop`.

## Things to check before cutting

- `Upstream288Pins` path-escape pins are `DUP` of `ReShadeShaderPackServiceTests.Sync_RejectsZipSlipEntry` and
  `LumaFrameworkDeploymentServiceTests.ExtractionPlan_RejectsZipSlip`. Confirm both fail for an absolute member.
- `OptiScalerDeploymentServiceTests.Update_CrashAtTheCommitWrite…` is `DUP` of the every-write walk only if that walk
  includes Update.
- `GameUninstallRound4Tests.Sweep_*`: each remover runs its own checks. I kept one per mechanism. Without the up-front
  check the journaled removal rolls back, so the loss is a later refusal, not a file.
- The three Wine pre-flight drops (ShortFuse, Standalone DLSS Enabler, Ultimate ASI Loader) rest on the editor's own
  refusal in `WineRegistryJournalTests.EnsureWhileWineRuns_IsRefusedBeforeTheStepIsJournaled`.
- The baseline run in `.scratch/results/base.trx` lists 10,105 cases. I read only that total.
