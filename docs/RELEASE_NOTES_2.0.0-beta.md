# Virgil 2.0.0-beta

Ce fichier de notes sert à toutes les versions 2.0.0-beta.N.

Bêta de Virgil 2.0 pour Windows 10/11 x64. La première bêta a suivi la réussite des 33 tests de l’alpha.25 ; la bêta.2 détaille les conseils du scan et corrige l’avertissement de démarrage ; la bêta.3 ajoute un assistant IA local optionnel, coupé par défaut ; la bêta.4 reprend le téléchargement de l’IA après une coupure et rend les réglages IA et le choix de la clé USB plus clairs ; la bêta.5 permet à « Parler à Virgil » de répondre même lorsqu’aucun rapport n’est encore enregistré ; la bêta.6 fait de « Parler à Virgil » une vraie conversation, met le moteur IA en veille après 10 minutes d’inactivité et permet de supprimer le module IA ; la bêta.7 ajoute des recommandations prudentes au Démarrage, la comparaison de deux rapports dans l’Historique, le choix du ton de Virgil et des capteurs matériels dans le Diagnostic.

## Contenu

- Scan : les recommandations et les priorités de l’Accueil indiquent quoi faire. « Voir le rapport » ouvre le « Rapport du scan ».
- Bêta.2 : dans le « Rapport du scan », chaque conseil explique pourquoi il apparaît, quoi faire, ce que ça apporte et où le faire.
- Bêta.2 : l’avertissement de démarrage indique « bêta », et les conseils liés à WinGet et à Windows Update sont plus clairs.
- Bêta.3 : un assistant IA local optionnel arrive. Il est coupé et hors ligne par défaut : il n’occupe ni mémoire ni processeur tant que vous ne l’activez pas.
- Bêta.3 : l’entrée « Parler à Virgil » reste grisée tant que l’IA est coupée.
- Bêta.3 : un panneau de réglages dédié vous permet de choisir le dossier du modèle, clé USB comprise. Sous 15 Gio de mémoire, un avertissement s’affiche sans rien bloquer. Rien n’est téléchargé sans votre permission explicite, et `llama-server` comme le modèle `Ministral-3-8B-Instruct-2512-Q4_K_M` (environ 5,2 Go au total) sont contrôlés par empreinte SHA-256.
- Bêta.3 : l’assistant, au ton cynique, lit vos rapports sans jamais rien modifier, et il s’arrête automatiquement à la fermeture de Virgil.
- Bêta.4 : le téléchargement du module IA reprend automatiquement là où il s’était arrêté après une coupure ou une annulation. La limite globale de 2 heures disparaît au profit d’une détection d’inactivité de 60 secondes, l’empreinte SHA-256 est recalculée et la progression affiche les Mo reçus, le débit et le temps restant.
- Bêta.4 : un accès direct « Réglages IA » apparaît dans la barre latérale ; l’entrée « Parler à Virgil » reste grisée tant que le module n’est pas installé et activé. Le panneau suit 4 étapes numérotées et affiche le lecteur (clé USB ou disque de l’ordinateur), son format, son espace libre et un bouton « Ouvrir le dossier ».
- Bêta.5 : « Parler à Virgil » répond désormais même lorsqu’aucun rapport n’est encore enregistré dans l’historique, sans inventer de mesure, et invite à lancer un premier scan depuis l’accueil pour toute question sur l’état du PC.
- Bêta.6 : « Parler à Virgil » devient une vraie conversation et se souvient des derniers échanges. Les boutons « Nouvelle conversation » et « Copier la réponse » apparaissent ; `Entrée` envoie la question et `Maj+Entrée` passe à la ligne. Si l’historique des rapports est illisible, un message dédié le signale.
- Bêta.6 : l’état « Moteur IA en mémoire » ou « Moteur IA en veille » est affiché. « Arrêter le moteur IA » libère la mémoire sans désactiver le module ni effacer la conversation, et le moteur se met en veille tout seul après 10 minutes d’inactivité.
- Bêta.6 : dans « Réglages IA », « Supprimer le module IA » demande une confirmation avant d’effacer le modèle, le moteur et les téléchargements partiels, sans toucher aux autres fichiers du dossier. À la désinstallation, le module IA du dossier par défaut n’est supprimé que si vous cochez la case de suppression des données ; un dossier personnalisé ou une clé USB n’est jamais supprimé.
- Bêta.7 : sur l’écran Démarrage, les colonnes « Recommandation » et « Impact estimé » indiquent, pour chaque entrée, « À conserver », « Sensible », « Désactivation possible » ou « À vérifier ». Rien n’est modifié automatiquement.
- Bêta.7 : dans l’Historique, le bouton `COMPARER` compare deux rapports en deux clics : un premier clic choisit le rapport de référence, un second affiche la comparaison, en lecture seule.
- Bêta.7 : dans « Réglages IA », « Ton de Virgil » permet de choisir Sobre, Taquin ou Cynique (Cynique par défaut). Ce choix s’applique aux répliques de Virgil et à l’assistant local, sans humour sur une confirmation ou un risque.
- Bêta.7 : dans l’onglet Processeur du Diagnostic, le bloc « Capteurs matériels (lecture seule) » affiche la batterie, la santé SMART des disques et la température des zones thermiques. Quand la mesure ne s’applique pas ou n’est pas fournie, il affiche « Non applicable (poste fixe) » ou « Non disponible ».
- Nettoyage : un dossier de plus de 500 fichiers est regroupé dans la revue, et la fenêtre de validation liste 20 cibles au plus.
- Mise à jour de Virgil depuis l’application : « Mettre à jour » télécharge l’installateur et vérifie son empreinte SHA-256 avant de vous demander confirmation.

## Vérifier et mettre à jour Virgil

Cliquez sur **Vérifier les mises à jour de Virgil**, puis sur **Mettre à jour** si une nouvelle version est proposée. Le résultat indique **À jour**, **Nouvelle version disponible** avec version et date, ou **Vérification impossible** avec son motif. Fermez Virgil dans toutes les sessions Windows avant de lancer le setup.

## SHA-256, signature et SmartScreen

L’installateur officiel et son fichier `.sha256` sont joints à la même release GitHub de `bassetthomas-design/virgil-2.0`. L’installateur n’est pas signé ; Windows SmartScreen peut afficher « éditeur inconnu ». Vérifiez le fichier téléchargé avec PowerShell :

```powershell
Get-FileHash .\Virgil-2.0.0-beta.7-win-x64-setup.exe -Algorithm SHA256
```

Comparez intégralement le résultat avec le fichier `.sha256`. En cas de différence, ne lancez pas le setup.

## Limites connues

- Bêta : sauvegardez vos données importantes.
- Au-delà de 500 fichiers, un dossier regroupé ne se décoche pas fichier par fichier, et la fenêtre de validation ne montre que 20 cibles.
