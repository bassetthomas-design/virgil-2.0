# Virgil 2.0.0-beta

Ce fichier de notes sert à toutes les versions 2.0.0-beta.N.

Première bêta de Virgil 2.0 pour Windows 10/11 x64. Les 33 tests de l’alpha.25 ont tous été réussis.

## Contenu

- Scan : les recommandations et les priorités de l’Accueil indiquent quoi faire. « Voir le rapport » ouvre le « Rapport du scan ».
- Nettoyage : un dossier de plus de 500 fichiers est regroupé dans la revue, et la fenêtre de validation liste 20 cibles au plus.
- Mise à jour de Virgil depuis l’application : « Mettre à jour » télécharge l’installateur et vérifie son empreinte SHA-256 avant de vous demander confirmation.

## Vérifier et mettre à jour Virgil

Cliquez sur **Vérifier les mises à jour de Virgil**, puis sur **Mettre à jour** si une nouvelle version est proposée. Le résultat indique **À jour**, **Nouvelle version disponible** avec version et date, ou **Vérification impossible** avec son motif. Fermez Virgil dans toutes les sessions Windows avant de lancer le setup.

## SHA-256, signature et SmartScreen

L’installateur officiel et son fichier `.sha256` sont joints à la même release GitHub de `bassetthomas-design/virgil-2.0`. L’installateur n’est pas signé ; Windows SmartScreen peut afficher « éditeur inconnu ». Vérifiez le fichier téléchargé avec PowerShell :

```powershell
Get-FileHash .\Virgil-2.0.0-beta.1-win-x64-setup.exe -Algorithm SHA256
```

Comparez intégralement le résultat avec le fichier `.sha256`. En cas de différence, ne lancez pas le setup.

## Limites connues

- Bêta : sauvegardez vos données importantes.
- La fenêtre d’avertissement au démarrage parle encore de version alpha ; elle sera corrigée dans une prochaine bêta.
- Deux messages winget restent techniques, et le conseil processeur du scan repose sur une seule mesure.
- Au-delà de 500 fichiers, un dossier regroupé ne se décoche pas fichier par fichier, et la fenêtre de validation ne montre que 20 cibles.
