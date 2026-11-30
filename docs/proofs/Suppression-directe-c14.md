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
| `Deletes_only_eligible_unlocked_files` | Pour chaque zone exécutable hors Corbeille, anciens Téléchargements et Restes, supprime seulement E, compte sa taille, conserve P/L/R et leurs octets, signale précisément L/R, puis retrouve L/R au scan. Sur la base, le magasin absent empêche toute suppression, donc E reste présent. Les 18 cas ont échoué localement sur la présence de E avant d’atteindre les assertions propres à Windows. |
| `Reads_before_delete_and_never_calls_disk_for_protected_candidates` | Vérifie l’ordre lecture/suppression, l’absence d’appel pour le fichier protégé, la taille effectivement lue, T3 et la progression. Sur la base, observé `Read:a.tmp, Read:b.tmp`, appels de suppression absents. |
| `Execution_has_no_quarantine_dependency` | Le constructeur et le source ne dépendent plus du magasin. Sur la base, le test trouve le paramètre `IQuarantineStore`. |
| `Previews_are_irreversible_and_keep_risk_and_critical_confirmation` | Compare effets, réversibilité et confirmations. Sur la base, l’aperçu TEMP renvoie `Full` au lieu de `None`. |
| `Result_effects_describe_files_and_recycle_bin_separately` | Vérifie les effets d’une zone et d’une sélection mixte. Sur la base, la zone TEMP est annoncée comme « Corbeille ». |
| `Report_attributes_only_recycle_bytes_to_recycle_bin` | Vérifie les textes du rapport et les compteurs distincts. Sur la base, le résultat TEMP annonce « 0 fichiers mis en quarantaine ». |
| `Selection_reports_file_and_recycle_totals_separately` | Vérifie l’avertissement, les détails, le message et le rapport mixte via le ViewModel. Sur la base, le texte dit « Fichiers : quarantaine uniquement. » et le total des fichiers serait attribué à la Corbeille. Motif établi sur le source. |
| `Personal_selection_row_describes_irreversible_deletion` | Vérifie que T7 ouvre le détail personnel. Sur la base, le détail commence par la description et mentionne « quarantaine uniquement ». Motif établi sur le source. |
| `Quarantine_panel_describes_legacy_items_and_keeps_manual_commands` | Vérifie le texte S4 et les quatre commandes dans le XAML. Sur la base, le premier texte mentionne la restauration pendant la rétention et la purge. Motif établi sur le source. |

## Assertions modifiées au titre de l’autorisation nommée

| Fichier et test | Avant | Après et raison |
| --- | --- | --- |
| `CleanupServicesTests.Execution_reports_locked_file_without_stopping_zone` | 1 fichier en quarantaine et 0 supprimé | 1 supprimé et 0 en quarantaine pour vérifier l’effet sur le fichier libre. |
| `CleanupServicesTests.Execution_honors_cancellation_between_files` | Au plus 2 mises en quarantaine et 0 suppression | Au plus 2 suppressions et 0 en quarantaine pour conserver le plafond après annulation. |
| `CleanupServicesTests.Execution_counts_deleted_bytes` | 2 fichiers et 25 octets en quarantaine, zéro supprimé | 2 fichiers et 25 octets supprimés, zéro en quarantaine pour vérifier la taille réellement libérée. |
| `CleanupServicesTests.Execution_report_aggregates_results_and_errors` | 1 fichier et 10 octets en quarantaine, zéro supprimé | 1 fichier et 10 octets supprimés, zéro en quarantaine pour vérifier l’agrégat du rapport. |
| `InterventionCleanupConfirmedPlanTests.CleanupDeletesOnceAndReusedPlanHasNoEffect` | 1 fichier en quarantaine et 0 supprimé | 1 supprimé et 0 en quarantaine pour le plan à usage unique. |
| `CleanupGroupsWindowsTests.PersonalRemnantNeedsCriticalAndMovesOnlyItsSelectedFileToQuarantine` | 1 mise en quarantaine de la cible et magasin à une entrée avant et après rejeu | Renommé `PersonalRemnantNeedsCriticalAndDeletesOnlyItsSelectedFile`. 1 suppression et 0 mise en quarantaine. Magasin vide avant et après rejeu, dossier absent. La cible et le fichier hors sélection restent vérifiés par leurs assertions de présence et d’absence. |
| `LotBureauWindowsTests.B3_Real_thumbnail_scan_and_cleanup_preserve_desktops_pins_taskband_and_icons` | Au moins 1 mise en quarantaine dans un nettoyage du cache Windows | Au moins 1 suppression et dossier de quarantaine absent. Analyse et exécution dans une racine temporaire vérifiée avant l’appel. Les relevés réels restent en lecture seule et comparés à l’identique. |
| `LotBureauCleanupTests.B1_Icon_cache_injected_after_preview_is_refused_at_execution_with_exact_reason` et `T1_Confirmed_execution_never_touches_exclusions_even_if_preview_is_forged` | Le double enregistre 0 ou 2 déplacements | Le double enregistre 0 ou 2 suppressions avec les mêmes chemins. Un déplacement lève une exception. Les fichiers du double restent présents et les lectures attendues restent vérifiées. |
| `CleanupSelectAllTests.Select_all_then_confirm_quarantines_and_restore_returns_identical_files` (Core) | 4 entrées en quarantaine, 0 suppression, puis restauration et comparaison des octets et chemins | Renommé `Select_all_then_confirm_deletes_directly_without_quarantine`. 4 fichiers et 20 octets supprimés, zéro mise en quarantaine, chaque original absent, magasin vide, dossier de quarantaine absent et aucun fichier `*.tmp`. La restauration historique garde ses propres tests. |
| `LotCorbeilleSelectionCoreTests.Recycle_selection_requires_reinforced_consent_and_never_empties_otherwise` | Sélection mixte `Partial` | `None` pour les deux effets irréversibles. |
| `CleanupGroupsTests.EveryPersonalFolderRequiresCriticalAndAnIdentifiedRemnant` | Effet contenant « quarantaine » | Égalité avec T2 pour expliciter la suppression définitive. |
| `CleanupGroupsTests.RecycleBinKeepsReinforcedIrreversibleApiAndCancellationStopsRemainingZones` | `Partial` selon le cas mixte, `None` sinon | `None` dans les deux cas pour les effets désormais irréversibles. |
| `MaintenanceContractTests.ContractAndLegacyExecutionHaveIdenticalSandboxEffectsAndMetrics` | 1 fichier et 32 octets en quarantaine, zéro supprimé | 1 fichier et 32 octets supprimés, zéro en quarantaine pour les métriques comparées des deux parcours. |
| `MaintenanceContractTests.ModuleContractReturnsActionsBoundToRealScanAndExecutesWithoutConcreteBinding` et `CancellationAfterDeletionErrorIsNotPreEffectRefusal` | Appels au préfixe `Quarantine:` | Préfixe `Delete:` dans les mêmes assertions de présence et d’unicité. |
| `ReportsHistoryTests.Mapper_creates_cleanup_report` | Fixture de 3 fichiers et 1024 octets en quarantaine, résultat contenant « quarantaine » | 3 fichiers et 1024 octets supprimés, résultat contenant « supprimés définitivement ». |
| `FakePcCleanupTests.Genuine_leftover_of_uninstalled_app_is_proposed` | « Mise en quarantaine des fichiers uniquement. » | T2 pour l’effet de la zone des Restes. |
| `QuarantineTests.PreviewBindsRetentionAndActionFreezesIt` | `Full` et effet avec conservation de 7 jours et effacement proposé | `None` et effet exact « Effet ». Le paramètre de rétention reste lié au hash. |
| `QuarantineTests.CleanupUsesQuarantinePortAndNeverDeleteEvenWhenMoveFails` | 0 appel de suppression, 0 octet supprimé et succès ou échec du déplacement | Renommé `CleanupDeletesDirectlyAndNeverTouchesExistingQuarantine`. Un appel de suppression, 1 fichier et 4 octets en cas de succès, zéro en cas d’échec, T3 exact en cas d’échec. Le magasin reste sans appel et conserve son entrée expirée. |
| `LegacyEffectArchitectureTests.GateRejectionReturnsBeforeEveryEffectBoundary` et `OnlyReviewedCoreConsumersMayAccessEffectAdapters` | Frontière `_quarantine.MoveToQuarantine(` et référence au port dans le service | Frontière `_disk.DeleteFile(` et références au port limitées au contrat et à l’action de quarantaine. |
| `CleanupViewModelTests.SelectionKeepsPreviewOrderAndRequiresOneDecision` | Rapport « Fichiers mis en quarantaine : 2 » | « Fichiers supprimés définitivement : 2 (2 Ko) » pour vérifier le compte et les octets. |
| `CleanupViewModelTests.ValidationPreservesTitleLabelMetricsAndSafety` | Texte de rétention ou « Effet » et avertissement de quarantaine ou d’irréversibilité | Effet de zone exact « Effet », avertissement « suppression définitive » hors Corbeille. |
| `CleanupViewModelTests.FakeActions.ExecuteZoneAsync` et `ExecuteSelectionAsync` | Double à compteurs de quarantaine hors Corbeille et progrès « Mise en quarantaine » | Résultat de 1 fichier et 1024 octets supprimés dans chaque cas, progrès « Suppression ». |
| `LongOperationLotCReviewTests.Quarantine_counts_use_correct_plural_in_final_summary_and_step` | 0, 1 et 2 fichiers en quarantaine | Renommé `Deleted_counts_use_correct_plural_in_final_summary_and_step`. Les mêmes valeurs illustrent le singulier et le pluriel de la suppression. |
| `LongOperationLotCWpfTests.Cleanup_multi_zone_final_panel_preserves_quarantine_and_untouched_summary` | Double de quarantaine et contrôle de « 2 fichiers en quarantaine » | Renommé `Cleanup_multi_zone_final_panel_preserves_deletion_and_untouched_summary`. Double de suppression et contrôle de « 2 fichiers supprimés définitivement ». |

Les appels énumérés de `CleanupExecutionService` passent de l’argument nommé `quarantine:` à la signature sans magasin. Cette adaptation concerne `CleanupServicesTests` (annulation, passage, expiration, rapport et helper d’exécution), `CleanupV2SafetyTests` (injection Corbeille, zone inexécutable, politique personnelle et dossier personnel), `InterventionCleanupConfirmedPlanTests` (refus, ordre des gardes et rejeu), `CleanupGroupsWindowsTests` (reste personnel), `LotBureauWindowsTests` (B3), `LotBureauCleanupTests` (B1 et T1), `CleanupSelectAllTests` Core (intégrité et suppression), `LotCorbeilleSelectionCoreTests` et `Alpha12CorbeilleCoreTests` (consentement), `MaintenanceContractTests` (parité, scan et annulation) et `QuarantineTests` (lecture des expirés et suppression). Les doubles témoins déjà instanciés et les assertions d’absence d’effets ont été conservés.

## Vérifications locales

- Sur la base, VSTest observe 23 cas Core en échec, dont les 18 cas par zone. Après le changement, les cinq cas indépendants des verrous et attributs Windows passent. Les 18 cas par zone sont réservés à Windows pour leur résultat final.
- Le filtre Core par noms de tests complets, hors catégorie Windows, donne 66 réussites et 0 échec.
- La sélection élargie Core hors catégorie Windows donne 278 réussites et un échec. `ReportsHistoryTests.Stored_json_masks_profile_paths_and_secrets` attend « Telechargements » sur Linux et échoue aussi sur le commit de tests rouges, avec le même message.
- La compilation des deux projets après le changement donne 0 avertissement et 0 erreur. La CI Windows reste la référence des cas Windows, WPF et UiTests.
- Le run Windows 541 confirme la réussite des suites `QuarantineViewModelTests`, `QuarantineTests`, `CleanupViewArchitectureTests`, `InstallerArchitectureTests`, `CompositionRootTests`, `CleanupLotAWpfReproductionTests`, `LotCorbeilleVidageViewModelTests`, `LongOperationArchitectureTests` et `SafeUiTests`. Les tests de `QuarantineTests` hors adaptation nommée et les autres suites sont passés tels quels. Les smoke tests ont validé le parcours en lecture seule et le contrôle de l’absence de changement de la quarantaine par `UiSession`.

## Runs CI

Le [run Windows 541](https://github.com/bassetthomas-design/virgil-2.0/actions/runs/46458072185) a validé le code et les tests de `193c2dadf01d36e4f0f64a208ae0294a31f691e0` sur le head de PR `1e97424a8f2e8c249482fba27db9cf2b4ea8ae26`, qui ajoute uniquement la documentation depuis ce commit. Compilation Release, 0 avertissement et 0 erreur. Les deux commandes de test de `build.yml` ont réussi avec 1 452 cas Core, 924 App et 14 UiTests.

Le résultat CI du head final, y compris si ce head modifie uniquement la preuve, est consigné dans la description de la PR.

## Fichiers modifiés

Tous les chemins modifiés figurent dans la liste autorisée. Les fins de ligne ont été vérifiées fichier par fichier. Le diff avec `-w` écarte notamment la réindentation de la préparation de B3. Aucun fichier de build ne figure dans les commits.

```text
 AGENTS.md                                          |   2 +-
 README.md                                          |   4 +-
 docs/ACTIONS.md                                    |   2 +-
 docs/ARCHITECTURE.md                               |   4 +-
 docs/proofs/Suppression-directe-c14.md             | 161 ++++++++++++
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
 37 files changed, 732 insertions(+), 179 deletions(-)
```

## Essai restant sur un vrai PC Windows

Confirmer un nettoyage et vérifier l’espace disque libéré dans l’Explorateur, l’absence de nouvelle entrée dans `%LOCALAPPDATA%\Virgil\Quarantine`, puis restaurer et vider des éléments historiques depuis l’écran Quarantaine.

La suppression est irréversible, y compris pour les Téléchargements et Restes personnels protégés par la confirmation `Critical`. Les gardes d’exécution précèdent `DeleteFile` sans seconde vérification par le magasin. `QuarantineRetentionDays` demeure dans l’aperçu sans effet sur la suppression. La quarantaine historique conserve son contenu jusqu’aux opérations manuelles.
