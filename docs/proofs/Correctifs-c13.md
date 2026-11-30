# Lot C13 — Retours alpha.12

Base `d2d9d35b39a57c250bae45685d7745d5aa840e7a`. Décision de virgil (relecture) sur la Corbeille et l’option Q. Option Q désactivée.

## P1 — Réparation à l’ouverture

À l’ouverture, la liste était vide (`InterventionsViewModel.cs`, l. 515–533). `MainWindow.ShowInterventions` donnait le focus au bouton Vérifier (l. 430–453). Vérifier et Scanner et réparer affichaient les actions liées à leurs constats (`InterventionsViewModel.cs`, l. 176–181). R1 et R3 se trouvent en bas de SYSTÈME et R2 en bas de STOCKAGE dans le catalogue complet.

La première apparition de la vue lance `AnalyzeCommand` si la liste est vide, si aucun rapport n’existe et si aucune opération n’est en cours. Le diagnostic existant s’exécute hors du fil UI lors de cette ouverture automatique. Le texte sous les boutons indique où retrouver ces actions après une vérification.

## P2 — Validation de la Corbeille

`PersonalFolderPolicy.cs` (l. 38–39 et 46–48) marquait la Corbeille comme personnelle. `CleanupActionPreviewFactory.cs` (l. 50) élevait alors le risque à Critical, propagé par `CleanupSelectionAction.cs` (l. 54–56) jusqu’au champ de saisie de `CleanupViewModel.cs` (l. 403–406).

La Corbeille conserve son marqueur personnel et requiert un plan Reinforced. Le récapitulatif annonce le vidage irréversible et le clic CONFIRMER LA SÉLECTION. Le titre de dossier personnel et la phrase restent requis pour les autres zones personnelles.

## P3 — Désinstallation Steam et Store

`ApplicationRegistryReader.cs` (l. 68) classait les commandes Steam avec chemin comme des commandes de registre. Il reconnaît maintenant le nom exact de l’exécutable et enregistre l’URI officielle seule. Le lanceur utilise cette URI via ShellExecute.

`ApplicationInventoryService.cs` (l. 124 et 137–152) rapprochait les entrées par nom et éditeur et retenait le type de la première. Une ligne WinGet msstore rejoint une correspondance Appx unique par nom normalisé, à partir des sources réellement émises par le parseur WinGet. La ligne fusionnée conserve l’identité du paquet Appx, son éditeur et l’ID WinGet. Les appariements ambigus entre plusieurs clés Appx gardent des lignes distinctes.

`ApplicationUninstallService.cs` (l. 253–258) appliquait le texte générique, avec 3010 traité comme une réussite. Le refus Store indique les paramètres Windows et le code d’erreur. `ApplicationsViewModel.cs` (l. 318, 445–448 et 735–740) affiche le message Store 3010 et enregistre le statut d’échec en individuel et en lot. WinGet 3010 conserve ses messages et sa classification.

## Tests rouges

Commit publié `ee4e143e51b2b495405a38f7cd2a8e8f1100117a`. Le commit local `c122ff13043cf71cbf94754ac735adb23796bbab` a le même arbre `85ab4b03efe43082a9e6964d57da6ab5e78381aa`. `dotnet build Virgil.sln -c Release -p:EnableWindowsTargeting=true` sur la copie Linux compile tous les projets avec 0 avertissement et 0 erreur.

| Test ajouté | Garantie | Attente sur la base et observation locale |
| --- | --- | --- |
| `CatalogueLoadsOnceUnlessAReportExists(false)` | R1 et R3 dans SYSTÈME, R2 dans STOCKAGE, disponibles dès l’ouverture. Aucun lancement ni validation. Le diagnostic n’est effectué qu’une fois. | La liste reste vide à la première apparition. Exécution WPF indisponible sous Linux. |
| `CatalogueLoadsOnceUnlessAReportExists(true)` | Le bilan présent conserve son état et son seul diagnostic. | Les assertions de conservation passent selon la lecture du code, puis la vérification commune échoue sur l’absence de l’aide. Exécution WPF indisponible sous Linux. |
| `AdvancedRepairsHintFollowsButtonRow` | Texte exact, style, retour à la ligne, position et visibilité. | Le nœud est absent du XAML de la base. Exécution du projet App indisponible sous Linux. |
| `RecycleCanBeConfirmedWithoutPhraseOrCancelled(false)` | La validation sans phrase exécute les deux zones et le champ de saisie dépend de `RequiresCriticalConfirmation`. | `RequiresCriticalConfirmation` est vrai sur la base. Exécution du projet App indisponible sous Linux. |
| `RecycleCanBeConfirmedWithoutPhraseOrCancelled(true)` | Annuler tout annule les deux zones depuis la même fenêtre sans phrase. | `RequiresCriticalConfirmation` est vrai sur la base. Exécution du projet App indisponible sous Linux. |
| `RecycleUsesReinforcedPlanAndDownloadsKeepCriticalPlan` | Le moteur émet et accepte un plan Reinforced, vide une seule fois la Corbeille simulée et refuse ce niveau pour les Téléchargements anciens. | Échec observé. Risque Critical au lieu de Sensitive. |
| `RegistrySteamCommandLaunchesOnlyOfficialUri`, deux formes | Conversion, validation et plan Steam. Seule l’URI nue est transmise au lanceur factice. Les commandes invalides restent hors Steam. | Deux échecs observés. Type RegistryUninstallString au lieu de Steam. |
| `StoreInventoryMergesSourcesInEitherOrder`, deux ordres | Une ligne avec type, source Appx, paquet, éditeur et ID WinGet attendus. Le classificateur autorise la désinstallation. | Deux échecs observés. Deux lignes au lieu d’une. |
| `StoreRefusalIncludesSettingsInSingleAndBatch(1)` | Erreur lisible dans le résultat et le rapport de chaque parcours. Vérifie aussi le succès Store 0 et WinGet 3010. | Échec observé. Message générique « Le désinstalleur a échoué (code 1). ». |
| `StoreRefusalIncludesSettingsInSingleAndBatch(3010)` | Même erreur pour Store 3010 en individuel et en lot. Les deux retours de succès restent identiques pour Store 0 et WinGet 3010. | Échec observé. Messages de lancement ou de fin à la place de l’échec. |

## Assertions modifiées

| Fichier et test | Avant | Après et raison |
| --- | --- | --- |
| `LotCorbeilleSelectionCoreTests.cs`, `Recycle_selection_requires_reinforced_consent_and_never_empties_otherwise` | Critical, refus du consentement Reinforced, consommation d’un plan avec la phrase. | Sensitive, refus de Simple, consommation d’un plan Reinforced sans texte. Le clic autorise le vidage. |
| `CleanupSelectionPolicyTests.cs`, `Intrinsically_personal_ids_reach_existing_critical_confirmation_even_without_known_folder_paths` | Critical pour la Corbeille. | Sensitive pour la Corbeille avec le drapeau Reinforced de sa définition réelle. |
| `CleanupScanTransitionTests.cs`, `Individual_personal_choice_requires_existing_typed_critical_consent` | Pour la Corbeille, phrase requise et non vide, saisie absente ou fausse annule. | Pour la Corbeille, phrase non requise et vide, clic exécute avec toute saisie. Le test reproduit le drapeau Reinforced du catalogue pour ce cas. |
| `LotCorbeilleSelectionTests.cs`, `Select_all_requires_click_before_executing_recycle_bin` | Avertissement double, phrase obligatoire et exacte, absence ou erreur de saisie annule la Corbeille. | Nouvel avertissement exact, absence de champ et phrase vide, le clic exécute Corbeille puis zone temporaire. |
| `Alpha11NettoyageTests.cs`, `Corbeille_et_zone_temporaire_executees_sans_phrase` | Annulation Corbeille puis exécution temporaire, deux demandes de confirmation, refus dans le statut, le rapport et le fil. | Exécution des deux zones, une demande, fin du nettoyage dans le statut et le fil, Corbeille dans le rapport. |
| `Alpha11NettoyageTests.cs`, `Le_texte_saisi_est_sans_effet_sur_la_selection_corbeille` | Le refus de la phrase annule la Corbeille. | Le clic suffit dans les deux cas et l’ordre des deux zones est identique. |

Les sélections de groupe, PASSER, ANNULER TOUT, le rejet des plans absents ou liés à un autre aperçu et la protection contre le rejeu sont toujours vérifiés.

## Vérification locale et CI

- Solution Release après correction, 0 avertissement et 0 erreur en compilation croisée Linux.
- `dotnet test --filter` sur `Alpha12CorbeilleCoreTests`, `Alpha12DesinstallationSteamStoreTests`, `LotCorbeilleSelectionCoreTests` et `CleanupSelectionPolicyTests` sur la base. 9 cas en échec attendu, dont les 7 nouveaux cas moteur, et 5 réussis.
- Même filtre après correction, complété par `CleanupGroupsTests`, `ApplicationsSteamRegressionTests`, `Alpha11DesinstallationTests` et `ApplicationsInventoryTests`. 95 cas réussis. Pour ces essais moteur, l’hôte de test de la copie Linux a été lancé avec le runtime .NET en retirant sa dépendance générée à WindowsDesktop. L’exécution Windows standard reste la référence.
- Filtre App sur `Alpha12CorbeilleTests`, `Alpha12ReparationOuvertureTests`, `LotCorbeilleSelectionTests`, `CleanupScanTransitionTests`, `Alpha11NettoyageTests`, `LotBureauViewModelTests`, `InterventionsViewModelTests`, `LotReparationBilanTests`, `Alpha11ReparationVisibleTests` et `CleanupViewModelTests`. L’hôte Linux ne fournit pas Microsoft.WindowsDesktop.App. La CI Windows exécute ces cas et les tests d’interface.
- [Run 538 — commit `462b1543f8bdabb76b0827b7e6f3ebe3b68867cc`](https://github.com/bassetthomas-design/virgil-2.0/actions/runs/46447983696). Compilation Windows Release avec 0 avertissement et 0 erreur. Moteur 1 429 réussis, application 921 réussis, interface 14 réussis. `LotBureauViewModelTests`, `InterventionsViewModelTests`, `LotReparationBilanTests`, `Alpha11ReparationVisibleTests`, `CleanupViewModelTests` et `CleanupGroupsTests` passent avec leurs fichiers d’origine.
- La CI du head final figure dans la description de la PR.

## Fichiers modifiés

Le diff est limité à la liste C13 et à l’autorisation ciblée sur `ApplicationsViewModel.cs`. Sortie de `git diff --stat origin/main...HEAD` pour la branche complète.

```text
 docs/proofs/Correctifs-c13.md                      |  94 ++++++++++++++
 src/Virgil.App/ViewModels/ApplicationsViewModel.cs |   9 +-
 src/Virgil.App/ViewModels/CleanupViewModel.cs      |   4 +-
 .../ViewModels/InterventionsViewModel.cs           |  13 +-
 src/Virgil.App/Views/InterventionsView.xaml        |   4 +
 src/Virgil.App/Views/InterventionsView.xaml.cs     |  11 ++
 .../Applications/ApplicationInventoryService.cs    |  27 +++-
 .../Applications/ApplicationRegistryReader.cs      |  33 ++++-
 .../Applications/ApplicationUninstallService.cs    |  14 ++-
 .../Cleanup/CleanupActionPreviewFactory.cs         |   2 +-
 src/Virgil.Core/Cleanup/CleanupSelectionAction.cs  |   3 +-
 tests/Virgil.App.Tests/Alpha11NettoyageTests.cs    |  18 ++-
 tests/Virgil.App.Tests/Alpha12CorbeilleTests.cs    |  46 +++++++
 .../Alpha12ReparationOuvertureTests.cs             | 125 +++++++++++++++++++
 .../Virgil.App.Tests/CleanupScanTransitionTests.cs |  17 ++-
 .../Virgil.App.Tests/LotCorbeilleSelectionTests.cs |  10 +-
 .../Virgil.Core.Tests/Alpha12CorbeilleCoreTests.cs |  75 ++++++++++++
 .../Alpha12DesinstallationSteamStoreTests.cs       | 136 +++++++++++++++++++++
 .../CleanupSelectionPolicyTests.cs                 |   6 +-
 .../LotCorbeilleSelectionCoreTests.cs              |   9 +-
 20 files changed, 605 insertions(+), 51 deletions(-)
```

## Essai sur PC Windows

Ouvrir Réparation, vérifier l’apparition de R1 à R3 et essayer leur lancement. Vider une Corbeille réelle via le récapitulatif sans saisie. Désinstaller un vrai jeu Steam et une vraie application du Microsoft Store.
