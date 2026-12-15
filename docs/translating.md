# Translating RHI Linux

Thank you for helping translate RHI Linux. You don't need to be a programmer or build RHI: a translation is **one text file** per language, and you can do everything in your web browser on GitHub. This is upstream RHI's [translation guide](https://github.com/RankFTW/RHI/blob/main/docs/translating.md) adapted for RHI Linux: the same files and rules, Linux folders.

## How it works

- [`src/RHI.Desktop/Languages/en.json`](../src/RHI.Desktop/Languages/en.json) lists every piece of RHI Linux's text that can be translated, in English.
- Each language is one file in the same folder, named after its language code: `fr.json`, `de.json`, `zh-CN.json`...
- Every line pairs a key (left) with your translation (right):

  ```json
  {
    "_language": "Français",
    "_translators": ["Your name"],
    "Updates": "Mises à jour",
    "Installed ReShade in {0}": "ReShade installé dans {0}",
    "Ui.OpenPrefix|Open prefix": "Ouvrir le préfixe"
  }
  ```

- There are three kinds of key:
  - **Upstream RHI's text** (`"Updates"`): the key is the English itself, exactly as upstream RHI writes it. RHI Linux uses upstream's keys wherever its text is the same, so upstream's translations (German, French, Scots, Russian, Simplified Chinese, Brazilian Portuguese) apply as they are, and a translation you make for upstream RHI works here too.
  - **RHI Linux's own text** (`"Ui.OpenPrefix|Open prefix"`): a name before the `|`, then the English. Translate only the English after the `|`, and never write the part before it in your translation.
  - **Status messages from RHI Linux's services** (`"platform|..."`, `"platform.exact|..."`, `"platform.pt|..."`): the same, translate what comes after the first `|`. A `platform|` line is a piece of a longer message (it often starts or ends with a space: keep it). For `platform.pt|` lines the service still writes the message in Portuguese; the key holds its English.
- Anything you haven't translated yet (missing, or left as `""`) shows in English. **A partial translation is welcome**: start with what people see most.
- [`Languages/STATUS.md`](../src/RHI.Desktop/Languages/STATUS.md) shows how far each language is. Your name from `_translators` is shown in Help › Credits.

## Pick your language code

The file name is the language code: the plain two-letter code (`fr`, `de`, `ru`, `ja`) unless your language has clearly different regional versions (`pt-BR` / `pt-PT`, `zh-CN` / `zh-TW`, `es-MX`). Other languages: the two-letter code from [this list](https://en.wikipedia.org/wiki/List_of_ISO_639_language_codes).

RHI Linux picks a language from the system language the first time it starts, as gettext programs do: the first entry of `LANGUAGE` it has a file for (unless the locale is `C` or `POSIX`), else `LC_ALL`, `LC_MESSAGES` or `LANG` (`pt_BR.UTF-8` is `pt-BR`). An exact match comes first (`pt-BR`), then the plain language (`fr` for `fr_CA`), then any region of it (`pt-BR` for `pt_PT`); Chinese goes by script (`zh_TW`, `zh_HK` → `zh-TW`, others → `zh-CN`). People can always choose another language in **Settings › General › Language and appearance**.

## Translate in your browser

You need a free GitHub account.

- **Start a new language:** open [`en.json`](../src/RHI.Desktop/Languages/en.json), click **Raw**, copy it all, then in the [Languages folder](../src/RHI.Desktop/Languages) **Add file › Create new file** named with your code (`fr.json`), paste, fill in `"_language"` (your language's own name: `"Français"`) and `"_translators"` (`["Your name"]`), translate the right-hand side, then **Commit changes › Propose changes › Create pull request**. Also add your code to [`languages.json`](../src/RHI.Desktop/Languages/languages.json), so RHI Linux downloads it.
- **Continue an existing language:** open its file, click the pencil, translate, then **Commit changes › Propose changes › Create pull request**.

Once it is merged, RHI Linux downloads the file by itself, so people get your translation without waiting for a release: a new language appears in Settings at once, and changes to the language in use are shown from the next start. It is also built into the next release.

## The rules

1. **Never change the key on the left.** If the English has a mistake, open an issue instead.
2. **Keep `{0}`, `{1}`, `{2}`...** You can move them anywhere in your sentence, but every one in the English must be in your translation and you can't add new ones. `{0:0}` or `{0:P0}` are copied exactly.
3. **Keep names as they are:** ReShade, RenoDX, DLSS, OptiScaler, NVIDIA, Steam, HDR, RHI, Proton, Wine, Heroic, Lutris and the others in [`glossary.txt`](../src/RHI.Desktop/Languages/glossary.txt). The check refuses a line where one is missing. (A line `Name ! Key, Key` there lists keys that may leave the name out: a code key such as `Set.CardWindows`, the Settings card "Windows" that is the app's windows, or the start of a key up to and past its `|`, such as `platform|Could not determine whether …`.)
4. **Keep `\n`**, and the spaces and symbols at the start and end of a text (`✅`, `⚠`, `·`, `—`, `...`): RHI joins some texts to others.
5. **Keep it short**, use one word for one thing everywhere, and match RHI's tone: short, plain, friendly, direct.
6. Lines starting with `_` describe the file: only fill in `_language` and `_translators`.

**Numbers ("1 game" / "5 games").** Some texts come as one form for exactly 1 and one for every other number. If your language changes the word for other numbers too, write the "many" form so it reads correctly for any number.

## Writing the file correctly

The file is JSON: every line except the last ends with a comma; text is inside straight double quotes; a double quote inside your translation is `\"`, a backslash `\\`; save as **UTF-8**; don't add the same key twice.

## See your translation in RHI Linux

1. Put your file in RHI Linux's data folder, `~/.local/share/rhi-linux/Languages/` (or `$XDG_DATA_HOME/rhi-linux/Languages/`; create `Languages` if it's missing), named with your language code (`fr.json`).
2. Open RHI Linux, go to **Settings › General › Language and appearance**, pick your language and click **Restart now**.
3. To change something: edit the file, save, restart RHI Linux.

A file in that folder is used instead of the one built into RHI Linux and the downloaded one (`~/.cache/rhi-linux/languages/`). Delete it when you're done. If a translated line shows in English, check that the key on the left is exactly the one in `en.json` and that its `{0}`s match.

## Keeping your translation up to date

With Python 3, from the repository folder:

```
python3 tools/i18n.py check            # what the pull request check runs: every file against en.json
python3 tools/i18n.py sync <code>      # add new lines (empty, to translate), remove unused ones; keeps your translations
python3 tools/i18n.py missing <code>   # list what's left to translate
python3 tools/i18n.py status           # rewrite Languages/STATUS.md
```

| Message | Fix |
|---|---|
| `not valid JSON` | A missing comma or quote, or an unescaped `"` inside a text. |
| `"..." is in the file twice` | Delete one of the two lines. |
| `"_language" must be the language's own name` | Fill in `"_language"` at the top. |
| `keep the same {0} {1}... as the English` | A placeholder is missing or extra. |
| `keep "ReShade" as it is` | That name must appear in your translation exactly as written. |
| `warning: ... isn't used by RHI Linux any more` | Not an error: `sync` removes it. |

## What isn't translated

Names of games, mods, components and stores; text from online data (install warnings and game notes, the RenoDX wiki, the message of the day, patch notes, PCGamingWiki, presets); RHI Linux's logs and Copy Report (they stay English so anyone can read them); version and build names, file names and paths; ReShade's own menus inside games.

## For developers

RHI Linux's code asks for text by key: `UiLocalizationService.Text("Ui.OpenPrefix")` (most classes wrap it as `T(...)`) in C#, `{DynamicResource Ui.OpenPrefix}` or `{l:T Ui.OpenPrefix}` in AXAML. `UiLocalizationService` finds that key in `en.json` as `"Ui.OpenPrefix|Open prefix"`, or through `Localization/SharedKeys.cs` when the code key reads another key (most are upstream's: `Set.SectionGeneral` → `"General"`). A key that is not a code key is looked up as it is (`Language.L("Updates")`).

To add text:

- **RHI Linux's own text:** add `"Area.Name|English": "English"` to `en.json` (the value is always the English after the `|`) and its Portuguese under the same key in `pt-BR.json`, then use `T("Area.Name")`. pt-BR has every string (`LanguageFilesTests.PtBr_TranslatesEveryKey`). Every dotted key the code or AXAML names must be in the files, and every one in the files must be used (`LocalizationKeyUsageTests`).
- **Text ported from upstream RHI:** use upstream's English as the key, exactly as upstream's `en.json` has it (`"Edit layout": "Edit layout"`), and show it with `Language.L("Edit layout")`, or add a `SharedKeys` row (`("Area.Name", "Edit layout")`) to give it a code key. Then run `python3 tools/i18n.py import-upstream <folder with upstream's Languages/*.json>`: on keys shared with upstream, upstream's translation wins in every language, pt-BR included. Where upstream's pt-BR has none yet, write one yourself (pt-BR must have every string).
- **The same English and Portuguese twice:** use one key, and point the other code keys at it with `SharedKeys` rows (`LocalizationTableTests.EveryPortugueseText_BelongsToOneKey`).
- **Changing English text** changes its key: rename the key in `en.json` and in every language file (or let `python3 tools/i18n.py sync <code>` drop the old line; that language then shows English until it is translated again).
- **A platform message** (RHI.Platform.Linux has no UI dependency and returns English): add `"platform|<text>"` for a piece of a message (replaced inside longer ones) or `"platform.exact|<text>"` for a whole one, with its pt-BR. `"platform.pt|<English>"` keys are for the older messages the services still write in Portuguese: pt-BR holds that Portuguese with `{0}` holes, and it is matched on the copy built into RHI (a drop-in or download only changes what is shown). `UiLocalizationService.PresentFor` shows the message in the UI language; a language without a line shows English, except pt-BR, which shows the "see the log" line instead (pt-BR has every message). A message defined as a constant in RHI.Platform.Linux also goes in `tests/RHI.Core.Tests/Fixtures/platform-message-constants.txt` (`LanguageFilesTests.PlatformConstants_HaveTheirKeysInEnJson`).
- **Placeholders:** text with `{0}`, `{1}`… goes through `UiLocalizationService.Format` / `FormatFor` (the UI language's number format) or `FormatInvariantFor` (counts and names in status lines). Never `string.Format` a translated text: a translation with wrong placeholders would throw there. The formatters fall back to the English, and the loader leaves out any entry whose placeholders differ from the English or that .NET can't parse as a format (`LanguageSafetyTests`).

Then run `python3 tools/i18n.py check` (the same checks as `LanguageFilesTests`, plus `en.json`'s own consistency) and `python3 tools/i18n.py status`.
