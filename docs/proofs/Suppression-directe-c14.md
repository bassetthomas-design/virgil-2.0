# Lot C14 — Suppression directe du Nettoyage

Base `43b1c3ec30754d19c762c8591a8ff8b0d92c47f3`, build Windows 540 du 30/11. Relecture confiée à virgil (relecture). À cette base, `CleanupExecutionService.cs` l. 293–302 déplaçait chaque fichier accepté vers la quarantaine via `MoveToQuarantine`. Les fichiers restaient sur disque jusqu’à un vidage manuel. La durée proposée était de 7 jours par défaut.

## S1 Exécution

Le service applique les gardes existantes, lit la taille courante et transmet le chemin normalisé à `ICleanupDisk.DeleteFile`. Une suppression réussie incrémente le nombre de fichiers et le nombre d’octets supprimés. Un fichier verrouillé, en lecture seule ou inaccessible au moment de la suppression reste en place et produit T3. Le parcours Corbeille continue de passer par son service Windows.

## S2 Aperçu et gardes

Les aperçus et sélections affichent les effets des zones avec `Reversibility.None`. Les risques et confirmations restent ceux du catalogue et des politiques existantes. La Corbeille est `Sensitive` sans phrase. Une sélection personnelle de Téléchargements ou de Restes exige la phrase `Critical`. L’aperçu expire après 10 minutes et le paramètre historique `QuarantineRetentionDays` reste présent dans les données confirmées.

## S3 Textes

`CleanupDeletionSummary` fournit le singulier et le pluriel, y compris « 0 fichiers supprimés définitivement », et calcule les compteurs du nettoyage de fichiers et de la Corbeille. Les rapports déjà enregistrés gardent leur contenu.

| Texte | Source | Formulation |
| --- | --- | --- |
| T1 | `AdditionalCleanupScanner.cs:33` | `"Suppression définitive après confirmation, sans restauration possible.", "Les autres dossiers ne sont pas parcourus pour les gros fichiers.", 450)` |
| T2 | `LeftoverAnalyzer.cs:39` | `CleanupRiskLevel.Medium, "Vérifiez l'identification du logiciel avant toute sélection.", "Suppression définitive des fichiers uniquement.", "Clés de registre : lecture seule.", 500)` |
| T3 | `CleanupExecutionService.cs:294` | `return CandidateDeleteResult.FailedFile($"Suppression impossible (fichier verrouillé, en lecture seule ou droits insuffisants) : {candidate.LogicalPath}.");` |
| T4 | `CleanupSelectionAction.cs:67–69` | `result.Steps.SelectMany(s => s.Errors).ToArray(), result.Steps.Where(s => s.DeletedFiles > 0).Select(s => s.Zone.Id == CleanupZoneId.RecycleBin` <br> `? $"Corbeille : {s.DeletedFiles} fichiers supprimés, {s.DeletedBytes} octets libérés. Suppression irréversible."` <br> `: CleanupDeletionSummary.Zone(s) + ".").ToArray(), [])` |
| T5 | `CleanupMaintenanceAction.cs:52` | `step.DeletedFiles > 0 ? [CleanupDeletionSummary.Zone(step) + "."] : [],` |
| T6 | `CleanupViewModel.cs:402` | `? "Corbeille : vidage irréversible via l'API Windows dès « CONFIRMER LA SÉLECTION »." : "Fichiers : suppression définitive, aucune restauration possible.";` |
| T7 | `CleanupSelectionItems.cs:20` | `(Preview.Definition.IsPersonalFolder ? "Dossier personnel — sélection ligne par ligne, confirmation critique, suppression définitive.\n" : "") +` |
| T8 | `CleanupViewModel.cs:493` | `$"{CleanupDeletionSummary.Files(result.DeletedFiles)} ; {result.SkippedFiles + result.ErrorFiles} non traités.");` |
| T9 | `CleanupViewModel.cs:596` | `? $"{progress.ProcessedFiles}/{progress.TotalFiles} fichiers ; {CleanupDeletionSummary.Files(progress.DeletedFiles)}, {progress.SkippedFiles + progress.ErrorFiles} ignorés."` |
| T10 | `CleanupViewModel.cs:629` | `? $"{progress.Message} : {progress.ProcessedFiles}/{progress.TotalFiles} fichiers — {CleanupDeletionSummary.Files(progress.DeletedFiles)}, {FormatBytes(progress.DeletedBytes)} libérés, {progress.SkippedFiles + progress.ErrorFiles} ignorés"` |
| T11 | `CleanupViewModel.cs:810–812` | `var recycleSummary = report.Results.Any(result => result.Zone.Id == CleanupZoneId.RecycleBin && result.Status == CleanupStepStatus.Completed)` <br> `? $"\nCorbeille vidée et vérifiée : {FormatBytes(CleanupDeletionSummary.RecycleBytes(report))} libérés." : "";` <br> `VirgilMessageRequested?.Invoke($"Nettoyage terminé.\n{string.Join("\n", report.Results.Where(r => r.Zone.Id != CleanupZoneId.RecycleBin && r.DeletedFiles > 0).Select(CleanupDeletionSummary.Zone))}{recycleSummary}\nRapport disponible.");` |
| T12 | `CleanupViewModel.cs:825` | `: $"{CleanupDeletionSummary.Zone(result)}.\n{result.ErrorFiles} fichiers non traités.");` |
| T13 | `CleanupViewModel.cs:830` | `StatusText = $"Rapport prêt : {CleanupDeletionSummary.Files(CleanupDeletionSummary.FileCount(report))} ({FormatBytes(CleanupDeletionSummary.FileBytes(report))} libérés), corbeille : {FormatBytes(CleanupDeletionSummary.RecycleBytes(report))} libérés.";` |
| T14 | `CleanupViewModel.cs:885–888` | `builder.AppendLine($"Fichiers supprimés définitivement : {CleanupDeletionSummary.FileCount(report)} ({FormatBytes(CleanupDeletionSummary.FileBytes(report))})");` <br> `foreach (var step in report.Results.Where(r => r.Zone.Id != CleanupZoneId.RecycleBin && r.DeletedFiles > 0)) builder.AppendLine(CleanupDeletionSummary.Zone(step));` <br> `builder.AppendLine($"Fichiers supprimés de la corbeille : {CleanupDeletionSummary.RecycleCount(report)}");` <br> `builder.AppendLine($"Volume libéré : {FormatBytes(report.DeletedBytes)}");` |
| T14 | `CleanupViewModel.cs:908` | `: CleanupDeletionSummary.Zone(result));` |
| T15 | `ReportMapper.cs:78` | `Result = result.Zone.Id == CleanupZoneId.RecycleBin ? $"{result.DeletedFiles} fichier(s), {ScanRules.FormatBytes(result.DeletedBytes)} libérés, {result.SkippedFiles} ignorés." : CleanupDeletionSummary.Zone(result) + ".",` |
| T15 | `ReportMapper.cs:99` | `$"{CleanupDeletionSummary.Files(CleanupDeletionSummary.FileCount(report))} ({ScanRules.FormatBytes(CleanupDeletionSummary.FileBytes(report))} libérés). Corbeille : {ScanRules.FormatBytes(CleanupDeletionSummary.RecycleBytes(report))} libérés.",` |
| T15 | `ReportMapper.cs:105` | `$"Zones analysées : {analyzedZones}\nZones exécutées : {executed.Count}\nZones passées : {skipped.Count}\nZones avancées refusées : {report.AdvancedRefused}\nEspace estimé : {ScanRules.FormatBytes(report.EstimatedBytes)}\nSuppression définitive : {ScanRules.FormatBytes(CleanupDeletionSummary.FileBytes(report))}\n{string.Join("; ", report.Results.Where(r => r.Zone.Id != CleanupZoneId.RecycleBin && r.DeletedFiles > 0).Select(CleanupDeletionSummary.Zone))}\nCorbeille — espace libéré : {ScanRules.FormatBytes(CleanupDeletionSummary.RecycleBytes(report))}\nÉléments à revoir : {report.ReviewItems} ({ScanRules.FormatBytes(report.ReviewBytes)})\nÉléments protégés : {report.ProtectedItems}\nFichiers ignorés ou verrouillés : {report.LockedFilesIgnored}\nAucun fichier personnel supprimé automatiquement.",` |
| S4 | `CleanupView.xaml:273` | `<TextBlock Text="Anciens éléments mis en quarantaine par les versions précédentes de Virgil. Le Nettoyage supprime désormais directement et n'y ajoute plus rien : restaurez-les ou videz la quarantaine pour libérer l'espace." TextWrapping="Wrap" />` |

## S4 Quarantaine existante

L’écran décrit les éléments des versions précédentes. Ses commandes actualisent, restaurent et vident manuellement les éléments, y compris les éléments expirés. Les services de quarantaine et l’installeur conservent leur comportement. Aucune opération automatique de purge n’a été ajoutée.

## S5 Périmètre

Le plan confirmé et les contrôles des restes, dossiers personnels, chemins, réanalyses, types de fichiers et âge restent en vigueur. Seuls les fichiers de l’aperçu éligibles au moment de l’exécution sont supprimés. Les dossiers restent en place. Le test B3 utilise un cache de miniatures de fixture sous `Path.GetTempPath()`, vérifie la racine avant exécution et compare les mêmes relevés Windows avant et après en lecture seule. L’audit a aussi identifié `LotCorbeilleVidageWindowsTests`, qui exerce déjà le vidage Windows sur le runner jetable. C14 laisse ce test et son parcours intacts. Le test de verrouillage de relevé B3 manipule ses propres fichiers pour éprouver la lecture des métadonnées et n’appelle pas le Nettoyage.

## S6 Doc

La décision produit du 30/11 est documentée dans `AGENTS.md`, `docs/ARCHITECTURE.md`, `docs/ACTIONS.md` et le tableau Nettoyage du README.

## Commit de tests rouges

Commit publié de tests seuls `374d387b1b80a68cbe0ff557b9f190091fbdf21a`. Les compilations Core et App ont été réalisées avec le SDK 8.0.419 et `TreatWarningsAsErrors=true`, avec 0 avertissement et 0 erreur. Sur Linux, les tests Core compatibles ont été exécutés via VSTest, avec un fichier runtime temporaire sous `/tmp` limité à .NET Core. Le build App fonctionne en ciblant Windows. L’hôte Linux ne fournit pas WindowsDesktop et VSTest ne charge pas les tests WPF. Les verrous et attributs du disque Windows sont vérifiés sur le runner Windows.

| Nouveau test | Garantie et échec à la base |
| --- | --- |
| `Deletes_only_eligible_unlocked_files` | Pour chaque zone exécutable hors Corbeille, anciens Téléchargements et Restes, supprime seulement E, compte sa taille, conserve P/L/R et leurs octets, signale précisément L/R, puis retrouve L/R au scan. Sur la base, le magasin absent empêche toute suppression, donc E reste présent. Motif vérifié par lecture du code, cases Windows. |
| `Reads_before_delete_and_never_calls_disk_for_protected_candidates` | Vérifie l’ordre lecture/suppression, l’absence d’appel pour le fichier protégé, la taille effectivement lue, T3 et la progression. Sur la base, observé `Read:a.tmp, Read:b.tmp`, appels de suppression absents. |
| `Execution_has_no_quarantine_dependency` | Le constructeur et le source ne dépendent plus du magasin. Sur la base, le test trouve le paramètre `IQuarantineStore`. |
| `Previews_are_irreversible_and_keep_risk_and_critical_confirmation` | Compare effets, réversibilité et confirmations. Sur la base, l’aperçu TEMP renvoie `Full` au lieu de `None`. |
| `Result_effects_describe_files_and_recycle_bin_separately` | Vérifie les effets d’une zone et d’une sélection mixte. Sur la base, la zone TEMP est annoncée comme « Corbeille ». |
| `Report_attributes_only_recycle_bytes_to_recycle_bin` | Vérifie les textes du rapport et les compteurs distincts. Sur la base, le résultat TEMP annonce « 0 fichiers mis en quarantaine ». |
| `Selection_reports_file_and_recycle_totals_separately` | Vérifie l’avertissement, les détails, le message et le rapport mixte via le ViewModel. Sur la base, le texte dit « Fichiers : quarantaine uniquement. » et le total des fichiers serait attribué à la Corbeille. Motif établi sur le source. |
| `Personal_selection_row_describes_irreversible_deletion` | Vérifie que T7 ouvre le détail personnel. Sur la base, le détail commence par la description et mentionne « quarantaine uniquement ». Motif établi sur le source. |
| `Quarantine_panel_describes_legacy_items_and_keeps_manual_commands` | Vérifie le texte S4 et les quatre commandes dans le XAML. Sur la base, le premier texte mentionne la restauration pendant la rétention et la purge. Motif établi sur le source. |

## Assertions modifiées au titre de l’autorisation nommée

- `CleanupServicesTests` : l.95-96 → `DeletedFiles == 1`, `QuarantinedFiles == 0` ; l.116-117 → `DeletedFiles <= 2`, `QuarantinedFiles == 0` ; l.157-160 → `DeletedBytes == 25`, `QuarantinedBytes == 0`, `DeletedFiles == 2`, `QuarantinedFiles == 0` ; l.226-229 → rapport `DeletedFiles == 1`, `QuarantinedFiles == 0`, `DeletedBytes == 10`, `QuarantinedBytes == 0`.
- `InterventionCleanupConfirmedPlanTests` l.190 → `DeletedFiles == 1`, `QuarantinedFiles == 0` (le reste de la ligne inchangé).
- `CleanupGroupsWindowsTests` : renommer `PersonalRemnantNeedsCriticalAndMovesOnlyItsSelectedFileToQuarantine` → `PersonalRemnantNeedsCriticalAndDeletesOnlyItsSelectedFile` ; le `QuarantineStore` l.29 reste construit comme témoin mais n'est plus passé ; l.39 → `DeletedFiles == 1` et `QuarantinedFiles == 0` ; l.40 → `Assert.Empty(quarantine.List())` et le dossier `quarantine` du bac à sable n'existe pas ; l.43 `Assert.Single(quarantine.List())` → `Assert.Empty(quarantine.List())`. Garde `Critical`, refus `Reinforced`, rejeu refusé et `untouched` présent : inchangés.
- `LotBureauWindowsTests` : l.48 → `DeletedFiles >= 1` ; ajouter `Assert.False(Directory.Exists(quarantineRoot))` (la variable l.24 reste) ; le commentaire l.57 peut dire « conserver les fichiers réels du runner ».
- `LotBureauCleanupTests` : l.41 → `DeletedFiles == 0` ; l.70 → `DeletedFiles == 2` ; l.47 et l.72 `effects.Quarantined` → `effects.Deleted` ; double `RecordingStorage` : propriété `Quarantined` renommée `Deleted`, `DeleteFile` → `Deleted.Add(path)` (sans effet disque, l.74 reste vrai), `MoveToQuarantine` → `throw new InvalidOperationException()`.
- `CleanupSelectAllTests` (moteur) : renommer `Select_all_then_confirm_quarantines_and_restore_returns_identical_files` → `Select_all_then_confirm_deletes_directly_without_quarantine` ; l.70-80 → somme `DeletedFiles == 4`, somme `DeletedBytes == 20`, chaque `QuarantinedFiles == 0`, chaque fichier absent, `store.List()` vide, dossier `quarantine` absent, aucun `*.tmp` restant sous `root` ; la partie restauration (l.73-79) est remplacée par ces assertions (la restauration de la quarantaine ancienne reste couverte, inchangée, par `QuarantineTests` et `QuarantineViewModelTests`).
- `LotCorbeilleSelectionCoreTests` l.24 : `Reversibility.Partial` → `Reversibility.None`.
- `CleanupGroupsTests` l.111 : `Assert.Contains("quarantaine", e)` → `Assert.Equal("Suppression définitive des fichiers uniquement.", e)` ; l.169 : `cancel ? Reversibility.Partial : Reversibility.None` → `Reversibility.None`.
- `MaintenanceContractTests` : l.169-172 → `DeletedFiles == 1`, `QuarantinedFiles == 0`, `DeletedBytes == 32`, `QuarantinedBytes == 0` ; l.233 et l.304 : préfixe `"Quarantine:"` → `"Delete:"` (même assertion `Contains` / `Single`). l.184-187 inchangées.
- `ReportsHistoryTests` : l.273 → `new CleanupStepResult(zone, CleanupStepStatus.Completed, 3, 1024, 1, 0, TimeSpan.FromSeconds(1), Array.Empty<string>())` sans initialiseur ; l.280 → `Assert.Contains("supprimés définitivement", …)`.
- `FakePcCleanupTests` l.31 → `"Suppression définitive des fichiers uniquement."`.
- `QuarantineTests` : l.42 → `Reversibility.None` ; l.43-44 → `Assert.Equal("Effet", Assert.Single(a.Effects))` ; renommer `CleanupUsesQuarantinePortAndNeverDeleteEvenWhenMoveFails` → `CleanupDeletesDirectlyAndNeverTouchesExistingQuarantine` : même `InlineData`, le double `Disk` reçoit `public bool FailDelete { get; init; }` et `DeleteFile` fait `Deletes++` puis lève `IOException` si `FailDelete`, sinon supprime le fichier du bac à sable ; `Store` n'est plus passé ; attendu : `disk.Deletes == 1`, `DeletedFiles == (fail ? 0 : 1)`, `DeletedBytes == (fail ? 0 : 4)`, `QuarantinedFiles == 0`, `ErrorFiles == (fail ? 1 : 0)`, `store.Calls` vide, `expired` toujours dans `store.Entries`, fichier présent si et seulement si `fail`, et si `fail` l'erreur unique vaut `"Suppression impossible (fichier verrouillé, en lecture seule ou droits insuffisants) : old.tmp."`. Les autres tests de `QuarantineTests` ne changent pas.
- `LegacyEffectArchitectureTests` : l.18 → `[InlineData("Cleanup/CleanupExecutionService.cs", "_disk.DeleteFile(")]` ; l.66 → `[InlineData("IQuarantineStore", "IQuarantineStore.cs|QuarantineMaintenanceAction.cs")]`.
- `CleanupViewModelTests` : l.232 → `"Fichiers supprimés définitivement : 2 (2 Ko)"` ; l.283-284 → `Assert.Equal("Effet", f.Vm.ValidationEffect)` ; l.286 → `id == CleanupZoneId.RecycleBin ? "irréversible" : "suppression définitive"` ; doubles l.649-651 et l.666-668 → `new CleanupStepResult(preview.Definition, CleanupStepStatus.Completed, 1, 1024, 0, ErrorFiles, TimeSpan.FromSeconds(1), Errors)` pour toutes les zones, sans initialiseur ; double l.661-662 : étape `"Mise en quarantaine"` → `"Suppression"`.
- `LongOperationLotCReviewTests` : renommer `Quarantine_counts_use_correct_plural_in_final_summary_and_step` → `Deleted_counts_use_correct_plural_in_final_summary_and_step` ; `InlineData` → `"0 fichiers supprimés définitivement"`, `"1 fichier supprimé définitivement"`, `"2 fichiers supprimés définitivement"` ; l.87-88 → `new CleanupStepResult(zone.Definition, CleanupStepStatus.Completed, count, 0, 0, 0, TimeSpan.Zero, [])`.
- `LongOperationLotCWpfTests` : renommer `Cleanup_multi_zone_final_panel_preserves_quarantine_and_untouched_summary` → `Cleanup_multi_zone_final_panel_preserves_deletion_and_untouched_summary` ; l.63-64 → `new CleanupStepResult(zone.Definition, CleanupStepStatus.Completed, 1, 1024, 0, 0, TimeSpan.Zero, [])` ; l.84 → `"2 fichiers supprimés définitivement"`.

- `CleanupServicesTests`, `CleanupV2SafetyTests`, `InterventionCleanupConfirmedPlanTests`, `CleanupGroupsWindowsTests`, `LotBureauWindowsTests`, `LotBureauCleanupTests`, `CleanupSelectAllTests` Core, `LotCorbeilleSelectionCoreTests`, `Alpha12CorbeilleCoreTests`, `MaintenanceContractTests` et `QuarantineTests` retirent l’argument optionnel `quarantine:` dans les appels énumérés de `CleanupExecutionService`. Les doubles témoins et leurs contrôles d’absence d’effet restent.
- `LotBureauWindowsTests.B3_Real_thumbnail_scan_and_cleanup_preserve_desktops_pins_taskband_and_icons` passe de la racine de miniatures Windows à une racine de fixture temporaire pour l’analyse et l’exécution pour éviter toute suppression de fichier réel. Les deux relevés du vrai système et leur assertion d’égalité restent présents.


## Vérifications locales

- Sur la base, les cinq régressions Core exécutables avec le runtime temporaire échouent aux assertions décrites ci-dessus. Après le changement, le même filtre de régressions ciblées donne 5 réussites.
- La sélection élargie Core hors catégorie Windows donne 278 réussites et un échec. `ReportsHistoryTests.Stored_json_masks_profile_paths_and_secrets` attend « Telechargements » sur Linux et échoue aussi sur le commit de tests rouges, avec le même message.
- La compilation des deux projets après le changement donne 0 avertissement et 0 erreur. La CI Windows reste la référence des cas Windows, WPF et UiTests.
- Les tests de restauration et de vidage manuels, l’architecture, la composition, les seuils et les scénarios de la Corbeille restent couverts par les suites existantes. Les résultats de leurs exécutions Windows seront relevés ci-dessous.

## Runs CI

Premier run Windows à relever après ouverture du brouillon. Le dernier commit de production est `193c2dadf01d36e4f0f64a208ae0294a31f691e0`. Les commits de documentation qui le suivent ont le même code et les mêmes tests.

Le résultat CI du head final, y compris si ce head modifie uniquement la preuve, est consigné dans la description de la PR.

## Fichiers modifiés

Tous les chemins modifiés figurent dans la liste autorisée. Le diff ignore les variations d’espaces de la même manière que le diff standard. Aucun fichier de build ne figure dans les commits.

```text
 AGENTS.md                                          |   2 +-
 README.md                                          |   4 +-
 docs/ACTIONS.md                                    |   2 +-
 docs/ARCHITECTURE.md                               |   4 +-
 docs/proofs/Suppression-directe-c14.md             | 152 +++++++++++
 .../Hosting/ServiceCollectionExtensions.cs         |   2 +-
 src/Virgil.App/ViewModels/CleanupSelectionItems.cs |   5 +-
 src/Virgil.App/ViewModels/CleanupViewModel.cs      |  25 +-
 src/Virgil.App/Views/CleanupView.xaml              |   2 +-
 .../Cleanup/AdditionalCleanupScanner.cs            |   2 +-
 .../Cleanup/CleanupActionPreviewFactory.cs         |   8 +-
 src/Virgil.Core/Cleanup/CleanupDeletionSummary.cs  |  25 ++
 src/Virgil.Core/Cleanup/CleanupExecutionService.cs |  33 +--
 .../Cleanup/CleanupMaintenanceAction.cs            |   2 +-
 src/Virgil.Core/Cleanup/CleanupSelectionAction.cs  |   8 +-
 src/Virgil.Core/Cleanup/LeftoverAnalyzer.cs        |   2 +-
 src/Virgil.Core/Reports/ReportMapper.cs            |   7 +-
 .../Alpha12SuppressionDirecteTests.cs              |  89 +++++++
 tests/Virgil.App.Tests/CleanupViewModelTests.cs    |  19 +-
 .../LongOperationLotCReviewTests.cs                |  10 +-
 .../Virgil.App.Tests/LongOperationLotCWpfTests.cs  |   7 +-
 .../Virgil.Core.Tests/Alpha12CorbeilleCoreTests.cs |   2 +-
 .../Alpha12SuppressionDirecteCoreTests.cs          | 281 +++++++++++++++++++++
 tests/Virgil.Core.Tests/CleanupGroupsTests.cs      |   4 +-
 .../Virgil.Core.Tests/CleanupGroupsWindowsTests.cs |  13 +-
 tests/Virgil.Core.Tests/CleanupSelectAllTests.cs   |  20 +-
 tests/Virgil.Core.Tests/CleanupServicesTests.cs    |  36 +--
 tests/Virgil.Core.Tests/CleanupV2SafetyTests.cs    |   8 +-
 tests/Virgil.Core.Tests/FakePcCleanupTests.cs      |   2 +-
 .../InterventionCleanupConfirmedPlanTests.cs       |  10 +-
 .../LegacyEffectArchitectureTests.cs               |   4 +-
 tests/Virgil.Core.Tests/LotBureauCleanupTests.cs   |  22 +-
 tests/Virgil.Core.Tests/LotBureauWindowsTests.cs   |  30 ++-
 .../LotCorbeilleSelectionCoreTests.cs              |   4 +-
 .../Virgil.Core.Tests/MaintenanceContractTests.cs  |  18 +-
 tests/Virgil.Core.Tests/QuarantineTests.cs         |  34 ++-
 tests/Virgil.Core.Tests/ReportsHistoryTests.cs     |   4 +-
 37 files changed, 723 insertions(+), 179 deletions(-)
```

## Essai restant sur un vrai PC Windows

Confirmer un nettoyage et vérifier l’espace disque libéré dans l’Explorateur, l’absence de nouvelle entrée dans `%LOCALAPPDATA%\Virgil\Quarantine`, puis restaurer et vider des éléments historiques depuis l’écran Quarantaine.

La suppression est irréversible, y compris pour les Téléchargements et Restes personnels protégés par la confirmation `Critical`. Les gardes d’exécution précèdent `DeleteFile` sans seconde vérification par le magasin. `QuarantineRetentionDays` demeure dans l’aperçu sans effet sur la suppression. La quarantaine historique conserve son contenu jusqu’aux opérations manuelles.
