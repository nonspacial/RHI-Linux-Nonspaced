# RHI Linux test sweep · Astra

Static review of all 724 files. The 805 findings are candidates. Confirm duplicate coverage by breaking the behaviour before removal. The 23 whole-file findings span 64 methods. The 99 theory trims remove 237 InlineData rows.

## Proposed build checks

These IDs are proposals. Use compilation symbols, syntax, generated catalogues and declared build inputs. No diagnostic should crawl the checkout. Enable each check before retiring its source scan.

| ID | Scope and check | Replaces |
| --- | --- | --- |
| RHI0005 | All production projects. Flag path construction from config, data or state roots without a classified BackupStores entry. Resolve against declared store symbols and retain catalogue exclusion and disjointness checks. | `BackupRestoreTests.Catalogue_ClassifiesEveryStoreTheSourceBuilds` |
| RHI0006 | All production projects. Reject Path.Combine or Join of XDG ConfigHome, DataHome, CacheHome or StateHome with rhi-linux outside RhiDataLocation. | `DataLocationTests.EveryRhiFilePath_StartsFromTheDataLocation` |
| RHI0007 | Platform.Linux deployment code outside toolkit primitives. Reject File.Copy, Move, Replace, WriteAll*, AppendAll* and FileInfo.CopyTo or MoveTo by resolved method. | `DeploymentRawWriteContractTests.DeploymentFiles_UseTheToolkitForEveryCopyMoveAndWrite` |
| RHI0008 | Desktop. Ban all System.Diagnostics.Debug.WriteLine overloads in BannedSymbols.txt. Keep log delivery checks. | `DesktopAppLogTests.DesktopCode_LogsRecoveredFailuresToTheAppLog_NotToDebugOutput` |
| RHI0009 | Desktop, Cli and CliProtocol. Flag Exception.Message or ToString flows to status, dialog, console or reply sinks outside approved error mapping. Allow diagnostic logs. | `ErrorPresentationTests.DesktopSources_NeverShowRawErrorText`<br>`ErrorPresentationTests.CliSources_NeverReplyWithRawExceptionText` |
| RHI0010 | All production projects. Reject PeArchitectureDetector.Detect on a game ExecutablePath or ad hoc ForcedArchitecture fallback outside GameArchitecture and metadata ingestion. | `GameArchitectureTests.EveryBitnessReadOfTheGame_GoesThroughTheResolver` |
| RHI0011 | Platform.Linux deployment batch services. Reject Task.Wait, `Task<T>`.Result and task awaiter GetResult calls by symbol. | `IniBatchContractTests.BatchServices_NeverBlockOnATask` |
| RHI0012 | Desktop. Reject String.Format when the format comes from UiLocalizationService.Text, TextFor or their wrappers. Use fallback-aware formatters. | `LanguageSafetyTests.NoDesktopCode_FormatsTranslatedTextWithStringFormat` |
| RHI0013 | Desktop view models. Flag store Save, Set or Reset calls outside a TryPersist delegate or declared persistence boundary. | `LibraryStateSessionTests.EveryViewModelStoreSave_GoesThroughTryPersist` |
| RHI0014 | Desktop. Resolve constant translation keys against generated catalogue symbols. Bind markup to typed, compiled resources. Keep runtime checks for dynamic keys and malformed language files. | `LocalizationKeyUsageTests.EveryKeyUsedInCodeOrXaml_ExistsInTheTables` |
| RHI0015 | All projects including tests. Match the installer ProductTag constant case-insensitively in C# tokens and trivia outside its declaration. Check declared text assets at build time. | `NeutralInstallerNameTests.SourcesAndTests_NameTheInstallerApp_OnlyInItsOneConstant` |
| RHI0016 | Platform.Linux, Desktop, Cli, CliProtocol and tests. Emit SupportedOSPlatform("linux") through shared MSBuild assembly attributes and treat CA1416 as an error. Exclude Core. | `ReleaseContractTests.LinuxOnlyAssemblies_DeclareLinux_SoCa1416CannotBreakTheWarningGate` |
| RHI0017 | All production projects. Reject SearchOption.AllDirectories and setting EnumerationOptions.RecurseSubdirectories to true outside the safe enumerator. | `ReleaseContractTests.NoSourceFile_WalksAllDirectories_RecursiveWalksGoThroughSafeFileEnumeration` |
| RHI0018 | Production projects. Restrict AppDomain and UI UnhandledException and TaskScheduler.UnobservedTaskException subscriptions to UiExceptionGuard. Verify required hooks at compilation end in Desktop. | `ReleaseContractTests.UnhandledExceptionHooks_AreInstalledOnlyByUiExceptionGuard` |
| RHI0019 | Platform.Linux. Reject calls bound to the context-free ReShadeIniManager.Apply overload. Require game context. | `ReShadeChannelTests.EveryReShadeIniWrite_GoesThroughTheGameOverload` |

## Cases that need care

- **Mixed tests.** Five SOURCE-TEXT drops target assertions only. Keep native FPS eligibility in DriverDisplaysDesktopTests, rendered membership changes in ManageCollectionsTests, install and selection in OptiScalerCogActionsTests, and both SettingsUi29610Tests persistence scenarios. Remove the documentation lookup from CliReplyContractTests while keeping real socket replies against fixtures. Shipped languages and executable packaging scripts are product inputs.
- **Hidden repetition.** Shared polling helpers, loops over translations and copied product tables evade simple attribute counts. For fix-wait, RHI0001 marks synchronization and RHI0002 marks clock use. A star applies once to shared code. Fixed fixture timestamps are hygiene. A cancellable infinite gate never depends on elapsed time.
- **History and safety.** Move surviving CLI, uninstall, safe-mode and deployment round cases into their features. Upstream288Pins catches credential forwarding on redirect, shader archive escapes and failed batch isolation. Preserve those behaviours. A simulated death during disposal also needs its race guard.
- **Structural safety checks.** JournalWiringTests, RepairStoreWiringTests and the XboxWriteGateTests atomic primitive inventory can catch newly introduced unguarded writers. Keep that protection until equivalent symbol checks cover new entry points.
