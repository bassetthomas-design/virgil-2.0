# Lot U1b — Mise à jour : messages d'erreur

## Contexte

Base vérifiée `1a3d685a4a85c1978391a6fb4bde349be9eea46b`. Dans `InstallUpdate`, l'appel à `DownloadAsync` n'était protégé que par le `finally` de réinitialisation. Après un échec de lancement, le ViewModel ignorait `LaunchError` et le code natif 1223, puis affichait le message générique à la ligne 168.

- C1. Une exception inattendue affiche « La mise à jour n'a pas pu être téléchargée. Rien n'a été lancé. La page de release reste disponible. » La commande d'ouverture retrouve l'URL de release détectée. Une `OperationCanceledException` conserve l'offre de mise à jour et affiche « Téléchargement annulé. Fichier supprimé, rien n'a été lancé. » Dans les deux cas, aucun installateur n'est lancé ni fichier partiel utilisé.
- C2. Un refus UAC 1223 détecté dans `LaunchError` par comparaison ordinale ou dans `Win32Exception.NativeErrorCode` affiche « Installation annulée : l'autorisation administrateur a été refusée. Virgil reste ouvert. » L'installateur est écarté et la page de release est proposée. Les autres échecs de lancement conservent le message générique.

## Tests

Commit de contrats publié `42c040f0ab799d0623665317333820bbc6b31b47`. Commit local de contenu identique `32d9fe7de5d1a6825b61b40c96e8959a7c3d7715`.

| Contrat | Attendu à la base avec le commit de contrats |
| --- | --- |
| T1 — quatre exceptions inattendues de téléchargement | DÉDUIT. L'exception de `DownloadAsync` se propage à la commande avant la vérification du statut. |
| T2 — 1223 renvoyé et 1223 levé | DÉDUIT. Dans les deux variantes, la base affiche le message générique d'échec de lancement. |
| T3 — annulation via le résultat `Failed(Cancelled)` | Garde, verte par construction. |
| G1 — messages U1 et interdits de source | Garde, verte par construction. |
| G2 — repères du téléchargeur, du dialogue, du lanceur et de la vue | Garde, verte par construction. |

Exécution locale impossible (runtime WindowsDesktop absent). La CI Windows `build.yml` fait foi. Compilation locale Release avec `EnableWindowsTargeting=true` en cours de vérification.

## Fins de ligne et périmètre

FL vérifiée. Les trois fichiers sont en UTF-8 sans BOM et en LF. Les comparaisons de textes dans les tests appliquent `ReplaceLineEndings("\n")` aux deux opérandes. Les fragments sont des tableaux C# et des chaînes sur une ligne. `git diff -w` a été inspecté et `git diff --check` est passé.

Résultat de `git diff --stat origin/main...HEAD` pour ce lot.

```text
 docs/proofs/U1b.md                                 |  42 +++
 .../ViewModels/VirgilReleaseViewModel.cs           |  25 +-
 tests/Virgil.App.Tests/U1bTests.cs                 | 281 +++++++++++++++++++++
 3 files changed, 346 insertions(+), 2 deletions(-)
```

Aucun fichier hors liste. Le téléchargeur, `ProcessRunner`, le dialogue, la vue et les workflows sont intacts, comme tous les tests existants.

## CI Windows

Dernier commit touchant la production ou les tests `190829e5249b91f4bb4aed647c6c6f1572ce8e81`. En attente du premier run du brouillon. Le workflow se déclenche sur la PR vers `main`.

## Vérifications sur un PC Windows

virgil (relecture) vérifiera un refus UAC réel pendant le lancement de l'installateur, avec le message dédié, Virgil ouvert et la page de release disponible, puis une annulation pendant le téléchargement.
