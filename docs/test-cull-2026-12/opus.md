# Test-cull sweep: opus (#412)

`opus.tsv` holds 964 rows covering all 724 files (`opus.progress` lists them). By verdict: 550 drop, 32 file-drop (3,490 lines), 126 rows, 75 fold, 19 lint, 162 fix-wait.

How to read the TSV:
- **A drop or file-drop row overrides any fix-wait row for the same test.** I wrote the waits first, across the whole suite, from a classifier (`../tmp/waits.py`).
- A few `fold:<the same test>` rows mean "keep it, but cut part of it". Each one names the part to cut. Examples: `ManageCollectionsTests.MultiSelect_…`, `OptiScalerCogActionsTests.TheVersionCard_…`, `NeuralRenderingCheckViewModelTests.EveryFixHint_…`.
- `fold:<SuiteName>` on a `*` row means rename the history-named partial or file, or merge it into the named suite. Its other rows list the drops inside that file.
- Row lists in `rows:` use the theory's own values, or a short form of them where a value is long.

## Proposed lint rules

The existing ids are RHI0001–RHI0004. Every rule below checks syntax or symbols, never the file system. AdditionalFiles is the only exception, for RHI0012.

| Id | Project(s) | What the diagnostic checks | Replaces |
| --- | --- | --- | --- |
| RHI0005 | RHI.Platform.Linux | Inside namespace `RHI.Platform.Linux.Deployment*`, any invocation whose target symbol is `System.IO.File.Copy/Move/Replace/WriteAll*/AppendAll*` or `System.IO.FileInfo.CopyTo/MoveTo`. It is symbol-based, so `using static`, aliases and line splits need no special handling. | `DeploymentRawWriteContractTests` (whole file, including its regex self-tests) |
| RHI0006 | RHI.Desktop; RHI.Cli + RHI.CliProtocol | A read of `System.Exception.Message`, or an `Exception` interpolated into a string, that reaches a string format, an interpolation or a `Text`/reply assignment. It is allowed only as an argument of `UiLocalizationService.Present`/`ErrorLineText` (Desktop) or the `log`/`DiagnosticLog` delegate (CLI), plus the `error = ex.Message` out-parameter assignment. | `ErrorPresentationTests.DesktopSources_NeverShowRawErrorText`, `ErrorPresentationTests.CliSources_NeverReplyWithRawExceptionText` |
| RHI0007 | RHI.Core, RHI.Platform.Linux, RHI.Desktop | Outside the types `GameArchitecture` and `DetectionHelpers`: an invocation of `PeArchitectureDetector.Detect` whose argument references a member named `ExecutablePath`, or any read of `ForcedArchitecture`. | `GameArchitectureTests.EveryBitnessReadOfTheGame_GoesThroughTheResolver` |
| RHI0008 | RHI.Desktop | In namespace `RHI.Desktop.ViewModels`, a call to `Save`/`Set`/`Reset` on a field whose type name ends in `Store` that is not lexically inside a lambda passed to `TryPersist(…)`. | `LibraryStateSessionTests.EveryViewModelStoreSave_GoesThroughTryPersist` |
| RHI0009 | RHI.Desktop | A `string.Format` whose format argument is an invocation of `UiLocalizationService.*` or of the `T`/`TF`/`Text`/`TextFor` helpers. A cleaner way: mark those methods `[TranslatedText]` and flag any `string.Format` fed by one. | `LanguageSafetyTests.NoDesktopCode_FormatsTranslatedTextWithStringFormat` |
| RHI0010 (optional) | all src | A string literal or identifier that contains `XboxInstallerApp.ProductTag`, outside `XboxInstallerApp.cs`. The `.json`/`.md`/`.axaml` part needs a `git grep -i` step in `validate.sh`. | `NeutralInstallerNameTests` (both tests) |
| RHI0011 | RHI.Core + callers | Hard to do as a pure analyzer. Two options: (a) declare every store through one `StorePaths` registry (`StorePath.Config("a/b")`) and assert the registry against `BackupStores` by reflection, with no source read; (b) an analyzer on `Path.Combine(LinuxPaths.RhiConfig/RhiData/RhiState, "<lit>"…)` that requires the literal path in a `BackupStores` const list. **The rule protects user data. Do not just drop it.** | `BackupRestoreTests.Catalogue_ClassifiesEveryStoreTheSourceBuilds` |
| RHI0012 | RHI.Desktop | With `Languages/en.json` as an AdditionalFile: a string literal passed to a parameter marked `[LocalizationKey]` (T/TF/Text/Format/TryPersist key) must be a key in en.json. For AXAML `{l:T Key}` and `DynamicResource`, add a small MSBuild check over the same AdditionalFile. | `LocalizationKeyUsageTests.EveryKeyUsedInCodeOrXaml_ExistsInTheTables` (the reverse check and the regex self-tests are dropped) |
| RHI0013 | all src | `Path.Combine(<member named ConfigHome/DataHome/CacheHome/StateHome>, "rhi-linux", …)` outside `RhiDataLocation`. | `DataLocationTests.EveryRhiFilePath_StartsFromTheDataLocation` |
| VSTHRD002 | RHI.Platform.Linux | Enable Microsoft.VisualStudio.Threading.Analyzers' sync-over-async rule as an error. Or drop it: it came from a review nit and no user ever hit it. | `IniBatchContractTests` |
| BannedSymbols | RHI.Core, RHI.Platform.Linux, RHI.Desktop, RHI.Cli | `F:System.IO.SearchOption.AllDirectories`, `M:System.IO.EnumerationOptions.set_RecurseSubdirectories(System.Boolean)`: "use SafeFileEnumeration" (a prefix's `z:` links to `/`). Suppressed in SafeFileEnumeration.cs. | `ReleaseContractTests.NoSourceFile_WalksAllDirectories_…` |
| BannedSymbols | RHI.Desktop, RHI.Core | `M:System.AppDomain.add_UnhandledException(…)`, `M:System.Threading.Tasks.TaskScheduler.add_UnobservedTaskException(…)`. Suppressed in UiExceptionGuard.cs. | `ReleaseContractTests.UnhandledExceptionHooks_AreInstalledOnlyByUiExceptionGuard` |
| BannedSymbols | RHI.Desktop | `System.Diagnostics.Debug.Write*/Print`: "use AppLog". | `DesktopAppLogTests.DesktopCode_LogsRecoveredFailuresToTheAppLog_NotToDebugOutput` |
| BannedSymbols | RHI.Desktop | `Avalonia.Media.Color.Parse/TryParse/From*`, `T:Avalonia.Media.Colors`, `T:Avalonia.Media.Brushes`. ThemeResources.cs suppresses; Transparent gets an allow helper. | `ColourThemeTests.NoCodeBuiltView_HoldsALiteralColour` |
| BannedSymbols or visibility | RHI.Platform.Linux | Make the `ReShadeIniManager.Apply` overload without `DetectedGame` private or internal to the manager, or ban its full `M:` signature. | `ReShadeChannelTests.EveryReShadeIniWrite_GoesThroughTheGameOverload` |
| Build property | RHI.Desktop.csproj | `AvaloniaUseCompiledBindingsByDefault=true` (with `x:DataType`): a renamed view-model property becomes a build error. | `CompiledBindingsTests` (38 rows) |
| Build property | Directory.Build.props | `[assembly: SupportedOSPlatform("linux")]` for every project; CA1416 checks it at build time. | `ReleaseContractTests.LinuxOnlyAssemblies_DeclareLinux_…` |
| Package pin | Directory.Packages.props | Pin the exact Avalonia version. | `MiddleEllipsisTextPinTests.AvaloniaIsThePinnedVersion` (keep `TextBlockInternalsStillExist` as the reflection tripwire) |

Extend RHI0001 so it exempts `Task.WaitAsync(timeout)`. Most `fix-wait` rows turn a `Task.WhenAny(x, Task.Delay(N))` hang guard into `x.WaitAsync(HangGuard)`.

## Patterns the rules miss

- **The brief's source-text grep misses 5 tests.** They find the repo by walking up to `RHI-Linux.sln` or `validate.sh`, or by going up `"..", "..", "..", "..", "..", "src"`:
  - `ReleaseContractTests` (3 tests)
  - `DataLocationTests.EveryRhiFilePath_StartsFromTheDataLocation`
  - `ReShadeChannelTests.NexusIni.EveryReShadeIniWrite_GoesThroughTheGameOverload`
  - `WaveTenIntegrationTests.Docs` (CHANGELOG/README)
  - `GameSettingsCogTests.Flyouts_…`

  The RHI0004 analyzer should also flag `AppContext.BaseDirectory` combined with `".."` or `"src"`, and look-ups of `RHI-Linux.sln`.
- **Polling helpers.** Many files carry their own `WaitUntil`/`Until`/`Settle`/`WaitAsync` helper (Task.Delay plus a bounded loop). One shared `ViewModelFixture.WhenAsync(Func<bool>, event)` based on PropertyChanged would fix about 40 `fix-wait` rows at once. `WhenSelectionProbeIdleAsync` already exists, but about 15 tests still poll `IsSelectionProbeBusy` by hand.
- **The same rule through many callers.** The "keep the lowest layer / one caller" rule fits better than the reason codes suggest:
  - "a landed ledger write is reported as landed": about 25 theories in LandedLineViewModelTests (two files), WaveTenIntegrationTests.CommitPoint and OptiScalerNightlyBuildPresenterTests;
  - "a hint names a control that exists": NeuralRenderingCheckFollowUpTests F2_*;
  - "status line shows stall, not cancel": DownloadIdleTimeoutViewModelTests and GitHubApiTimeoutViewModelTests;
  - NVIDIA settings at both the service and the view model.
- **Settings round-trips per feature.** About eight tests each check that one feature's field survives a settings save (`SettingsSnapshot_Carries…`, `SettingsStore_RoundTrips…`). `SettingsSnapshotRoundTripTests` already covers every property by reflection.
- **Theories that re-type a table** (MIRROR in rows form). Examples:
  - wrapper-program lists in `LaunchHandoffClassifierTests.StoreHandoffs` (83 rows; about 22 cut);
  - proxy-name lists (OptiScaler ProxyName 9, Dlssg2030 6, MfgUnlocker);
  - GPU model names (19 + 11 + 11 rows across three files that overlap);
  - store suffix lists (16 rows).

  The rule "one row per branch" catches these, but only if someone reads the source to find the branches. I did for a few, for example `GraphicsApiDetector.IsHelperBinary`.
- **History-named tests in feature files.** Many keepers carry review ids in their names (`S1_`…`S22_`, `R3_S7_`, `CouncilR1_`, `Review_R2c_`, `F2_`, `U1_`, `M1_`). The rules only ask for history-named *files* to be folded. Renaming the tests is cheap and makes the next cull easier.
- **Tests of test infrastructure.** `SimulatedDeathTests`, `UiThreadStandInTests` and `TestIsolationGuardTests` test helpers, not product code. I kept SimulatedDeath and TestIsolationGuard: if those helpers break, every crash test or isolation guarantee silently stops meaning anything. I dropped UiThreadStandInTests. The rules say nothing about this case.

## Real guards the rules might wrongly remove

- **`GameSettingsCogTests.Flyouts_HaveRoomForTheGameSettingsPanel_AndNeverScrollSideways`.** This is an owner test (commit a1ac52cd). I marked it a drop because it reads source and checks pixel widths, but a flyout that scrolls sideways can hide controls. If it goes, record a screenshot in its place, or rebuild the check on a laid-out view.
- **`BackupRestoreTests.Catalogue_ClassifiesEveryStoreTheSourceBuilds`.** It reads source text, but it is the only thing that stops a new store being silently left out of backups. Replace it (RHI0011, or the registry plus reflection) before deleting it.
- **`DeploymentRawWriteContractTests`, the RHI0005 file.** Game-file safety. Land the analyzer first.
- **`Upstream288Pins.Pin288_Token_IsNotCarriedToCodeloadAfterARedirect` and `Pin288_ShaderPackSync_RefusesDotDotAndAbsoluteMembers`.** Named as upstream pins, but they are the only cover I found for a token leak and a shader-pack path escape. Move them; do not drop them.
- **`DetectionFixes294Tests`.** Named after an upstream version, but it holds the API-detection helper exclusions (wrong API means a wrong ReShade DLL name in the game). Rows trimmed; fold it into GraphicsApiDetectionTests.
- **`ManagedComponentKindTests.PersistedValues_StayAsReleasedAndAsWave14Saved`.** Looks like a MIRROR of enum values, but users' ledgers store those numbers. Keep it; rename it.
- **The LandedLine collapse.** If the landed-line note is built per caller rather than by one shared helper, keep one test per distinct builder. I assumed one shared helper and did not verify it.
- **`GameUninstallRound4Tests` Sweep_* (per-remover linked-ReShade.ini pre-checks).** I kept all of them because I found no shared helper. If one exists, keep a single representative.
- **Waits inside real-process tests** (ExternalArchiveRunner, D3DCompilerToolInstaller, LaunchFailureReporting, OverlayPause watchdog). These run real processes on purpose (STANDIN proof), so a TimeProvider can only replace the timer, not the process. Some waits there will stay as hang guards.

## Biggest wins

1. **Per-string translation and wording tests: about 130 tests dropped or file-dropped.** This includes WaveOneMessageLocalizationTests (778 lines), Wave12, ReviewPlatformA, Mfg/NightlySwitch/StatusLine localisation, every `*_InPortuguese` and `Strings_ExistInBothLanguages` test, and LocalizationTableTests' English-word heuristics. LanguageFilesTests and LanguageSafetyTests stay as the whole-file guard.
2. **About 25 source-text tests move to lint or are dropped.** That is 19 lint rows, which give 9 RHI analyzers plus 5 BannedSymbols and 3 build-property entries, plus about 20 AXAML-reading layout tests dropped as COSMETIC. Five of these were outside the brief's grep.
3. **UI layout and wording.** LayoutsTests (19 drops), the Spotlight page and list layout engine (about 30), ResponsiveLayoutLogicTests, InlineCogPlacement, SettingsLayoutParity and SettingsUi29610, Cog*, StatusBar wording, plus large theory-row cuts (LaunchHandoffClassifier, GameSearch, GPU model tables, Grammar, StoreNameSuffix).
