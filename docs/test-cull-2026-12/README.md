# Test cull, December 2026 (#412)

The evidence behind the cull merged as #418. Four models each swept the whole wave 15 suite on their own, at
`ref/w15-tests-untrimmed` (dcc04b4b: 724 files, 6,252 tests, 2,902 theory rows), against the rules in
[`docs/testing.md`](../testing.md).

| File | What it holds |
| --- | --- |
| `astra.tsv`, `astra.md` | GPT-6.3 Astra (Codex, high): 805 findings |
| `sol.tsv`, `sol.md` | GPT-6.2 Sol (Codex, high): 695 findings |
| `opus.tsv`, `opus.md` | Claude Opus 5.5 (high): 964 findings |
| `fable.tsv`, `fable.md` | Claude Fable 5.2 (high): 1,873 findings |
| `votes.tsv` | Every test in the untrimmed suite: each model's verdict and reason code, the number of drop votes, and whether the cut removed it |

A findings line is `file, test (or * for the whole file), verdict, reason code, why`. The verdicts are `drop`,
`file-drop`, `fold:<test>`, `rows:<kept rows>`, `lint:<rule>` and `fix-wait`. The reason codes are listed in the
sweep brief, which is summarised in `docs/testing.md`.

## How the votes became the cut

| Drop votes | Removed | Kept |
| --- | --- | --- |
| 4 | 210 | 0 |
| 3 | 125 | 0 |
| 2 | 289 | 8 |
| 1 | 1 | 829 |
| 0 | 10 | 4,780 |

- **3 or 4 votes:** removed after a check of the ones in safety areas.
- **2 votes:** each test read, then removed.
- **1 vote:** kept. Fable judged about 520 files by name, and several of its single-vote "cosmetic" picks are behaviour tests.
- **Removed with 0 or 1 votes:** the source-reading tests that the analyzers in `src/RHI.Analyzers` now replace, and one zip-slip test that a stronger theory covers.
- **Kept with 2 votes:** the guards the orchestrator kept against the votes, listed in #412.
- **Theory rows:** cut only where 2 or more models voted `rows` and none of them kept the row.

`SettingsPathsTests` (2 votes, removed) came back after it caught a wrong "Settings › …" path in council round 2. See
`docs/testing.md`.

`fix-wait` lines are the input for #414 (real-time waits).

## Rebuilt files

The original files were lost when their scratch worktree was force-removed after the merge. They were rebuilt on
2026-12-17 by replaying each sweeper's recorded commands, in order, against the same untrimmed checkout. Each rebuilt
file matches the per-verdict counts its model reported when it finished.
