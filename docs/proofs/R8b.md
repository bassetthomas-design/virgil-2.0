# Lot R8b — Filtre Applications

## Contexte

La réserve de la revue R5 concernait le Ctrl+clic ou le Ctrl+Espace sur le segment actif d’Applications. La liaison du `ListBox` pouvait transmettre `null` à `SelectedFilter`. Le rappel à la ligne 83 relançait alors le rendu avec la branche `_ => true` de `FilteredApplications()`. L’inventaire complet, composants protégés compris, s’affichait avec aucun segment actif.

La branche a été créée sur `00f1f194f9ab8cbe50f26b746e73d117df37a00a`, puis rebasée sur `origin/main` à `efce054b8de044963a4d9be64c4fa591b1ae8942`. Le ViewModel et le XAML Applications sont identiques à ceux de `55e1b15ccb8a4e1c73d2292ed9c6f15eff1e53b4`.

## Correction

Le diff de production ajoute le champ `_lastSelectedFilter`, initialisé à « Applications », et remplace le corps de `OnSelectedFilterChanged`. Après réception de `null`, le rappel rétablit la dernière valeur et revient. Le rappel imbriqué appelle `RenderApplications()` une seule fois. Le run Windows #569 a montré que la notification rétablissait le ViewModel, tandis que le `ListBox` restait à l’index `-1`.

Après `InitializeComponent()`, le constructeur d’`ApplicationsView` abonne le gestionnaire à `ApplicationFilterBox.SelectionChanged`. Le gestionnaire attend la fin de la mise à jour de la liaison à la priorité `Background` et resélectionne le segment correspondant au filtre si la liste est toujours vide. Il préserve les sélections existantes et les valeurs sans segment, dont « TOUT ». L’abonnement dans le constructeur permet au test de contraste de charger le XAML brut sans code-behind. La priorité `Background` préserve les trois appels à la priorité `Input` du code d’origine.

Le XAML, les tests existants, les textes, les valeurs et règles de filtre, la recherche, le tri et les flux de désinstallation sont inchangés.

## Tests

Le commit `37ed64dbb53d0a88db85dc797a87ee7293532e41` ajoute uniquement les trois tests. Son arbre et celui du commit de production `e0247d8794fca7e5d5cae0a7d00c97fc7fe0e513` sont identiques aux arbres compilés localement. La compilation de la solution à chacun de ces deux arbres donne zéro avertissement et zéro erreur avec `dotnet build Virgil.sln -c Release -p:EnableWindowsTargeting=true` sous Linux.

| Test | Résultat sans correctif | Résultat avec le correctif |
|---|---|---|
| N1a — `Null_filter_from_the_view_restores_the_previous_filter` | Échec **OBSERVÉ** sur la base de travail, où la première désélection donne `null` au lieu de « Applications ». Même échec **DÉDUIT** à `55e1b15`, dont le ViewModel est identique. | Réussi. Vérifie les cartes dans leur ordre, « Applications », « Store », « TOUT » et la dernière notification. |
| N1b — `Deselecting_the_active_segment_keeps_it_selected` | Échec **DÉDUIT** à `55e1b15`. La désélection transmet `null` et ramène l’index à `-1`. | Réussi en CI Windows. Le test désélectionne les segments « Store » et « Applications » et vérifie la valeur, l’index et le contenu du segment rétabli. |
| G1 — `Filter_values_without_segment_and_search_are_unchanged` | Verte par construction à `55e1b15` et réussie sur la base de travail. | Réussie. Vérifie cinq valeurs et une recherche avec puis sans résultat. |

La commande `dotnet test --filter` ciblant N1a et G1 s’arrête au démarrage du testhost sous Linux faute de `Microsoft.WindowsDesktop.App`. Un exécutable temporaire `net8.0` a invoqué directement les deux méthodes compilées et leurs assertions xUnit sur les binaires de chaque commit. Les trois tests vérifient que le runner et le dialogue factices restent sans appel.

## CI Windows

- Le [run Windows #569](https://github.com/bassetthomas-design/virgil-2.0/actions/runs/46610736205) passe N1a et G1, mais N1b observe `SelectedFilter == "Store"` et `SelectedIndex == -1` pour un index attendu de `2`.
- Le [run Windows #573](https://github.com/bassetthomas-design/virgil-2.0/actions/runs/46631529116) passe N1b avec le premier gestionnaire. Deux gardes échouent à cause de l’attribut XAML `SelectionChanged` et de la quatrième occurrence de `DispatcherPriority.Input`.
- Le [run Windows #574](https://github.com/bassetthomas-design/virgil-2.0/actions/runs/46633060615) vérifie le dernier commit de code `f02ee22c19b993ff0959fe16a09e692b05dbbabb`. Le run est vert, avec zéro avertissement et zéro erreur à la compilation. N1a, N1b, G1, les deux gardes et les tests de fumée UI passent. Le bilan est de 1 452 tests moteur, 986 tests application et 14 tests UI.

Le résultat de la CI du head contenant cette preuve figure dans la description de la PR pour virgil (relecture). [Vérifications de la PR #123](https://github.com/bassetthomas-design/virgil-2.0/pull/123/checks)

## Périmètre du diff

Sortie de `git diff --stat origin/main...HEAD`.

```text
 docs/proofs/R8b.md                                 |  53 +++++++++
 src/Virgil.App/ViewModels/ApplicationsViewModel.cs |  12 +-
 src/Virgil.App/Views/ApplicationsView.xaml.cs      |  24 ++++
 .../ApplicationsFilterSelectionTests.cs            | 130 +++++++++++++++++++++
 4 files changed, 218 insertions(+), 1 deletion(-)
```

`git diff --check`, `git diff -w` et le contrôle UTF-8 sans BOM et LF ont été effectués.

## Essai sur un PC Windows

Faire un Ctrl+clic puis un Ctrl+Espace sur le segment actif et vérifier que le segment reste sélectionné et que les cartes affichées correspondent toujours au filtre.
