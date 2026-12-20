# Localizing Registry Editor

Use the English `Resources/Strings.resx` in both `src/Regedit` and `src/Regedit.Core` as the source. Keep a translation with its project, resource name, English text, resource comment and the control or diagnostic that displays it. Include a sample value for each placeholder. When a label is ambiguous, add context to the English `<comment>` so the next translator sees it too.

## Naming resources

Use `Scope_Meaning` with PascalCase on each side of the underscore. Choose a stable UI role or feature for the scope and describe what the text means there. For example, `Permission_CreateSubkey` is a Windows access right and `JournalOperation_EditValue` identifies a recorded edit. Keep the same key in every language.

Share a key when the meaning, object and grammatical role are the same. Split it when those differ, even if the English labels match. Keep the permission `Permission_SetValue` separate from the planned write `RegistryFileOperation_SetValue`. Update generated property references in C# and `Localize Key=` references in XAML together. Keep identifiers for grouping, automation, storage and control flow independent of resource names and values.

## Writing a resource comment

Read the call sites, including XAML bindings and the code that formats or joins strings. Start with the UI location and role, such as a menu command, permission, filter, result or spoken label. Then explain the affected object and what the user can infer. Include only the constraints that matter for that resource.

Before translating, follow each key from its control or message to the code that supplies it. Check the condition that selects the text and what happens if the user activates the control. For example, `JournalCommand_RevertEditEllipsis` starts a reversal, while `JournalRevert_SuccessfulReversal` opens a record of one that already happened. Read each placeholder argument at the call site. The inline rename editor receives a column header even though the user is editing a row.

When correcting a comment, search for the old comment across both catalogs. Verify each use separately, including sibling messages for success, failure and cancellation. Check any copies in translated files against the corrected English comment. A repeated comment can be accurate when the usage is identical. If a key has no callers, check for runtime lookups before removing it.

- For actions, say what changes and what stays intact. For status messages, say what has been confirmed. An incomplete journal entry lacks a recorded final state. The registry write may have succeeded.
- For formatted text, identify each placeholder with its full format specifier and explain its value. Name the surrounding resource for a fragment. Preserve literal commands, syntax, units, significant whitespace and line breaks.
- For a count, check which numbers select each form. In Czech, try 0, 1, 2 and 5 in the assembled text. When one form covers several grammatical cases, a label followed by a count can work, as in `Hodnoty: 5`.
- For a fragment or closely related label, name the other resource using its full key. Explain how the parts fit together.

## Deciding when to share a translation

1. Group entries from both projects by target locale and exact English text, including case, whitespace and punctuation. Keep every project and resource name in the group. Start with the current English source and comments before consulting older translations.
2. Compare the role, object, timing and grammar at each use. Record which entries can share a translation and why any others need separate wording. Review the decision again if the text, comment or usage changes.
3. Translate each distinct meaning, then write the result back by project and resource name. Keep the keys separate even when their current translations agree. Check the reverse grouping for different actions or states that accidentally acquired identical wording.

| English | Context | Czech |
|---|---|---|
| Delete | `RegistryCommand_Delete` deletes the selected registry items | Odstranit |
| Delete | `Permission_Delete` grants the right to delete a key | Odstranit |
| Edit value | `RegistryCommand_EditValue` opens the value editor | Upravit hodnotu |
| Edit value | `JournalOperation_EditValue` identifies a recorded edit | Úprava hodnoty |
| Set value | `Permission_SetValue` grants write access | Nastavit hodnotu |
| Set value | `RegistryFileOperation_SetValue` describes a planned write | Nastavení hodnoty |
| Active | `WatchStatus_Active` indicates running capture | Aktivní |
| Active | `JournalFilter_Active` selects unarchived entries | Aktivní |
| Active | Notification still in the stack, including one hidden by a collapsed group | Aktivní |
| Key note | Inspector label and matching search field | Poznámka ke klíči |

## Choosing a term

Look up the English **definition** in the Microsoft Terminology Collection before choosing a Windows term. The English term IDs below identify the intended meanings in the TBX files. Use the tables as examples of standalone UI labels and adapt the grammar for sentences.

- A registry key is a node in the tree (`155738`). A subkey is a child node (`117215`). A value is a named or default entry stored in a key.
- A hive (`61969`) can be loaded from a file and unloaded. A branch is the subtree starting at any key. Unloading a hive detaches it and keeps its file.
- A byte (`25722`) contains eight bits. Preserve the unit in counts, offsets and limits.

| Language | Registry | Key | Subkey | Value | Hive |
|---|---|---|---|---|---|
| cs-CZ | Registr | Klíč | Podklíč | Hodnota | Podregistr |
| de-DE | Registrierung | Schlüssel | Unterschlüssel | Wert | Struktur |
| es-ES | Registro | Clave | Subclave | Valor | Subárbol |
| fr | Registre | Clé | Sous-clé | Valeur | Ruche |
| it-IT | Registro di sistema | Chiave | Sottochiave | Valore | Hive |
| ja-JP | レジストリ | キー | サブキー | 値 | ハイブ |
| ko-KR | 레지스트리 | 키 | 하위 키 | 값 | 하이브 |
| nl-NL | Register | Sleutel | Subsleutel | Waarde | Component |
| pl-PL | Rejestr | Klucz | Podklucz | Wartość | Gałąź rejestru |
| pt-BR | Registro | Chave | Subchave | Valor | Hive |
| pt-PT | Registo | Chave | Subchave | Valor | Ramo do Registo |
| zh-CN | 注册表 | 项 | 子项 | 值 | 配置单元 |
| zh-TW | 登錄 | 機碼 | 子機碼 | 值 | 登錄區 |

- The Enter key (`51249`) is a keyboard key. An API key (`2138004`) is a credential. BYOK refers to the user's API key.
- The change journal is the name of a tool. Archiving hides a journal entry. Unarchiving makes it visible again. Reverting undoes the registry changes.
- A note attached to a key or value can be removed independently of the object. A watch records changes. Pausing its display leaves capture running.

| Language | Enter key | API key | Change journal | Note | Watches |
|---|---|---|---|---|---|
| cs-CZ | Klávesa Enter | Klíč rozhraní API | Deník změn | Poznámka | Sledování |
| de-DE | Eingabetaste | API-Schlüssel | Änderungsprotokoll | Notiz | Überwachungen |
| es-ES | Tecla Entrar | Clave de API | Diario de cambios | Nota | Supervisiones |
| fr | Touche Entrée | Clé API | Journal des modifications | Note | Surveillances |
| it-IT | Tasto Invio | Chiave API | Registro delle modifiche | Nota | Monitoraggi |
| ja-JP | Enter キー | API キー | 変更履歴 | メモ | 監視 |
| ko-KR | Enter 키 | API 키 | 변경 기록 | 메모 | 모니터링 |
| nl-NL | Enter-toets | API-sleutel | Wijzigingslogboek | Notitie | Bewakingen |
| pl-PL | Klawisz Enter | Klucz interfejsu API | Dziennik zmian | Notatka | Obserwacje |
| pt-BR | Tecla Enter | Chave de API | Diário de alterações | Nota | Monitoramentos |
| pt-PT | Tecla Enter | Chave de API | Diário de alterações | Nota | Monitorizações |
| zh-CN | Enter 键 | API 密钥 | 更改日志 | 备注 | 监视项 |
| zh-TW | Enter 鍵 | API 金鑰 | 變更記錄 | 註記 | 監看項目 |

## Reviewing a change

1. Translate by feature. Read the command, accessible name, confirmation, success notification and failure message together. Check the reverse action as well. A command describes what will happen. A notification describes what already happened.
2. Keep placeholders, format specifiers, significant whitespace and literal syntax intact. Examples include `{0:N0}`, `{query}`, `.reg`, `hex(type):` and `match:keys,names`. Use the actual localized menu labels in instructions.
3. Run `dotnet run --project tests/Regedit.Tests -- --suite localization`. The suite checks resource names, catalog coverage, placeholders and selected pairs that must remain distinct. Add a pair to `LocalizationTests` when two actions, states or targets could be confused. Singular and plural text may legitimately coincide.
4. Ask a fluent reviewer to check the changed UI and diagnostics in each language. Start with deletion, access grants and revocation, rollback and export. Have the reviewer describe what will change, what will remain and whether the operation already happened. A test comparing two strings cannot detect a reversal when both translations are distinct.
5. Check both projects in the release build. Verify the app theme heading in Settings and open a disposable file with an invalid `.reg` header in the preview to check the Core diagnostic. Check wrapping and accessible names in the same language.
