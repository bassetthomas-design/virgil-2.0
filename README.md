# Virgil 2.0

**Statut :** préversion Windows `v2.0.0-beta.5` publiée le 25 décembre 2026. La branche `main` (`359a370`) contient en plus les lots M8, M9 et M10 du module IA local, fusionnés après la bêta.5 et pas encore publiés.

Virgil est un assistant PC Windows local : diagnostic ponctuel, maintenance après confirmation et interface WPF sombre/orange. La réécriture propre remplace l'import de Virgil v1.

## Installer la bêta

Télécharger `Virgil-2.0.0-beta.5-win-x64-setup.exe` et `Virgil-2.0.0-beta.5-win-x64-setup.exe.sha256` depuis la même [release bêta.5 du dépôt officiel](https://github.com/bassetthomas-design/virgil-2.0/releases/tag/v2.0.0-beta.5). Publication .NET 8 self-contained Windows x64 : aucun SDK requis. L’installateur Inno Setup distribue aussi le helper élevé.

Dans PowerShell, depuis le dossier de téléchargement, calculer l’empreinte de l’installateur. Adapter le chemin si le fichier se trouve dans un autre dossier.

```powershell
Get-FileHash .\Virgil-2.0.0-beta.5-win-x64-setup.exe -Algorithm SHA256
```

Comparer intégralement le résultat à l’empreinte du fichier `.sha256` publié. En cas de différence, ne pas lancer l’installateur. Le hash détecte une différence de fichier et ne remplace pas une signature d’éditeur.

L’installateur de cette bêta est non signé et aucun certificat de signature n’est livré. Windows SmartScreen peut afficher « éditeur inconnu » ou bloquer le lancement faute de réputation. Vérifier la provenance GitHub et le hash avant de décider de poursuivre. Pour poursuivre depuis le bandeau, ouvrir « Informations complémentaires », puis « Exécuter quand même ». Garder SmartScreen et l’antivirus activés.

Un avertissement bêta s’affiche à chaque lancement.

Depuis une version déjà installée, le bandeau Version permet de vérifier les mises à jour de Virgil. « Mettre à jour » télécharge l’installateur et vérifie son empreinte SHA-256 avant de demander confirmation. Le détail des versions bêta figure dans les [notes de version bêta](docs/RELEASE_NOTES_2.0.0-beta.md).

## Les écrans de navigation

« Livré » décrit le périmètre indiqué, sans attester toutes les ambitions du module. Les livraisons et leurs sources figurent dans le [statut](docs/PROJECT_STATUS.md) et la [preuve documentaire](docs/proofs/Lot-S2-Docs.md).

| Écran | Capacité actuelle | État |
| --- | --- | --- |
| Accueil | Quatre tuiles, accès au dernier rapport et tuile Priorités ouvrant la liste de l’accueil. Le scan et le diagnostic conservent leurs constats par source. L’encadré « CONNEXION ET SÉCURITÉ RÉSEAU », à droite des priorités et hors de la rangée des tuiles, propose « Actualiser », « Voir l’écran Réseau » et « Détails » (« Mesuré à HH:mm »). | livré |
| Scan | Scan rapide ou analyse approfondie, en lecture seule. Les recommandations et les priorités de l’accueil indiquent quoi faire ; « Voir le rapport » ouvre le « Rapport du scan », où chaque conseil explique pourquoi il apparaît, quoi faire, ce que ça apporte et où le faire. | livré |
| Nettoyage | Trois groupes, aperçu, sélection, confirmation, suppression définitive et récapitulatif actualisé à chaque changement de sélection. Sections complémentaires repliables avec totaux. Le cache d’icônes et les raccourcis épinglés sont protégés. Le Nettoyage supprime directement depuis le lot C14 ; la section « Quarantaine » ne sert plus qu’à restaurer ou vider les anciens éléments. Le nettoyage Windows couvre Windows Update, Delivery Optimization et les composants, avec décomptes et gardes. Un dossier de plus de 500 fichiers est regroupé dans la revue, et la fenêtre de validation liste 20 cibles au plus. « Tout sélectionner » inclut la Corbeille disponible. Le vidage est vérifié ou le résultat indique pourquoi Windows ne peut pas le confirmer. | livré |
| Diagnostic | Relevé ponctuel CPU/RAM/disques/réseau/GPU/processus, note et « À vérifier en priorité » (trois constats au plus). « Actualiser le diagnostic » relance le relevé. « Voir les processus » apparaît si une charge CPU ou mémoire d’au moins 85 % est confirmée sur deux relevés espacés de 5 s à 5 min. | partiel |
| Ressources | Écran séparé de Diagnostic, avec mesures CPU/RAM et actions sur les processus après confirmation. | partiel |
| Applications | Inventaire, recherche et désinstallation officielle individuelle ou multiple après confirmation, y compris les jeux Steam via le client officiel. | livré |
| Mises à jour | Scan WinGet, Windows Update, Microsoft Store et Steam, avec résultats conservés en cas de vérification partielle. Steam affiche les états des jeux et propose « Ouvrir Steam » quand le client est fermé ou hors ligne. « Tout mettre à jour » et « Mettre à jour » pour un seul élément proposent un aperçu, une confirmation et un contrôle final. | partiel |
| Démarrage | Inventaire ; activation, désactivation et restauration des autorisations reconnues, avec sauvegarde et confirmation | partiel |
| Réseau | État réseau et lien vers Réparation. Le bandeau permanent et l’encadré d’accueil ouvrent cet écran existant. | livré |
| Réparation | « Vérifier » et « Scanner et réparer » limités aux commandes autorisées, dont SFC, DISM et `chkdsk /scan` en ligne. Vérification du disque système planifiable au prochain redémarrage et remise à zéro de Windows Update, sur sélection et confirmation après analyse. Progression par étape, bilans en français et correctif Services pour la file d’impression. | partiel |
| Rapports | Historique local, détail et export texte | livré |
| Parler à Virgil | Discussion locale avec le module IA local optionnel, en lecture seule sur les rapports. L’entrée reste grisée tant que le module n’est pas installé et activé dans « Réglages IA ». | optionnel, désactivé par défaut |
| Réglages IA | Configuration du module IA local en 4 étapes : dossier ou clé USB, autorisation du téléchargement, téléchargement et vérification, activation. Suppression confirmée du module. | livré |

La barre latérale compte donc les onze écrans historiques, puis « Parler à Virgil » et « Réglages IA ». La vue `VirgilReleaseView` permet aussi de vérifier les versions GitHub et de mettre à jour Virgil. Elle n'est pas un bouton de navigation.

Le bandeau « Connexion & Sécurité réseau » affiche les badges « Internet : … » et « VPN : … » dans l’en-tête de tous les écrans. Un clic ouvre Réseau. L’infobulle indique l’état Internet, le VPN et la protection, avec « Mesure locale en lecture seule uniquement. ». Le moteur (routes, Wi-Fi et sondes d’accès Internet) était déjà livré dans l’alpha.9 sans interface. Il ne modifie aucun réglage système, ne demande aucune élévation et n’installe rien. L’affichage ne promet pas une sécurité totale. La mesure périodique a lieu au plus toutes les 30 s, les transitions sont confirmées après 5 s et les notifications suivent un délai de 30 s par clé.

Le Microsoft Store utilise la voie officielle de Windows. Steam a un suivi par jeu. Les jeux des autres lanceurs, dont Epic Games et Ubisoft Connect, sont signalés comme non pris en charge automatiquement. Le BIOS et le firmware sont affichés pour information.

Le visage de Virgil réagit à l’état de l’application et ses répliques s’affichent progressivement. « Signaler un problème » ouvre une issue GitHub préremplie dans le navigateur sans envoi par Virgil.

## Module IA local optionnel

Le module IA local est arrivé avec la bêta.3 et a été complété jusqu’au lot M10 sur `main`. Il est désactivé et hors ligne par défaut : tant qu’il n’est pas activé, il n’occupe ni mémoire ni processeur, et l’entrée « Parler à Virgil » reste grisée.

- **Installation guidée.** « Réglages IA » suit 4 étapes numérotées. L’étape 1 choisit le dossier du modèle, par défaut `%LOCALAPPDATA%\Virgil\ia`, ou un autre dossier, clé USB comprise ; le panneau affiche le lecteur, son format, son espace libre et un bouton « Ouvrir le dossier ». Un lecteur FAT32 est refusé, car il n’accepte pas les fichiers de plus de 4 Go, et il faut au moins 6 Go libres.
- **Accord explicite.** Rien n’est téléchargé sans la case « J’autorise le téléchargement depuis Internet ». Le moteur `llama.cpp` pour processeur (`llama-server`, environ 28 Mo) et le modèle `Ministral-3-8B-Instruct-2512-Q4_K_M.gguf` (environ 5,2 Go au total) sont contrôlés par empreinte SHA-256. Le téléchargement reprend là où il s’était arrêté après une coupure ou une annulation, et la progression affiche les Mo reçus, le débit et le temps restant.
- **Mémoire.** Sous 16 Go de mémoire vive, un avertissement indique que le module risque d’être lent, sans bloquer l’activation.
- **Conversation.** « Parler à Virgil » est une discussion locale en lecture seule à partir des rapports Virgil : l’assistant, au ton cynique, ne modifie rien sur le PC et le serveur n’écoute que sur `127.0.0.1`. Depuis le lot M8, la conversation garde les derniers échanges (3 au plus, 3 000 caractères au plus). « Nouvelle conversation », « Copier la réponse », l’envoi par Entrée (Maj+Entrée pour une nouvelle ligne) et l’indicateur « Virgil réfléchit… » sont disponibles. Sans rapport enregistré, Virgil répond sans inventer de mesure et invite à lancer un premier scan ; si l’historique est illisible, un message dédié le signale.
- **Moteur.** Le lot M9 affiche l’état « Moteur IA en mémoire » ou « Moteur IA en veille ». « Arrêter le moteur IA » libère la mémoire sans désactiver le module ni effacer la conversation. Après 10 minutes d’inactivité, le moteur se met en veille automatiquement. Il s’arrête aussi à la fermeture de Virgil.
- **Suppression.** Le lot M10 ajoute « Supprimer le module IA » dans « Réglages IA », avec une confirmation en deux étapes (« Confirmer la suppression » / « Annuler »). Seuls le modèle, le moteur, les téléchargements partiels et le dossier d’exécution sont supprimés ; le dossier choisi et les autres fichiers qu’il contient sont conservés, et le module repasse à l’état désactivé. À la désinstallation de Virgil, le dossier par défaut `%LOCALAPPDATA%\Virgil\ia` n’est supprimé que si la case de suppression des données est cochée ; un dossier personnalisé ou une clé USB n’est jamais supprimé.

## Limites actuelles

- La source Windows du Diagnostic ne fournit pas la température CPU et affiche les données non exposées comme indisponibles. Aucun monitoring continu du système ni budget CPU mesuré en usage Windows.
- Aucun projet Agent/Tray ni icône Virgil dans la zone de notification.
- Réparation reste partielle : après analyse, la réinitialisation du cache du Microsoft Store (`wsreset.exe`) est disponible sur sélection et confirmation si l’exécutable est présent. Le lot R2 ajoute la vérification planifiée du disque système au prochain redémarrage. Le lot R3 ajoute la remise à zéro complète de Windows Update (`virgil-update-reset`) après analyse, confirmation et vérification du point de restauration. L’hôte réel reste à essayer sur un PC Windows.
- Démarrage reste partiel : logos et recommandations absents, impact et temps avant/après non mesurés.
- L’historique propose le détail et l’export texte, sans export PDF ni comparaison.
- Le fil Communication et les répliques de Virgil n’offrent aucun réglage de ton.
- Au-delà de 500 fichiers, un dossier regroupé du Nettoyage ne se décoche pas fichier par fichier, et la fenêtre de validation ne montre que 20 cibles.
- Le module IA local reste optionnel : sous 16 Go de mémoire vive, il risque d’être lent. Les lots M8, M9 et M10 ne sont pas encore dans une préversion publiée.

La publication ne prouve pas une validation manuelle complète sur un vrai PC Windows. Les notes de la bêta rappellent de sauvegarder les données importantes. Les essais manuels de bout en bout, notamment du module IA local sur un vrai PC, ne sont pas attestés ici.

## Sécurité et références

Les actions à effet utilisent un aperçu et un `ConfirmedPlan`. Le nettoyage conserve ses gardes et supprime définitivement après confirmation ; les changements système concernés exigent un point de restauration vérifié. Les processus protégés ne sont pas proposés à la fermeture.

- [Statut et livraisons](docs/PROJECT_STATUS.md) : suivi des préversions et des livraisons.
- [Notes de version bêta](docs/RELEASE_NOTES_2.0.0-beta.md) : contenu des versions 2.0.0-beta.
- [Spécification des actions](docs/ACTIONS.md) : référence historique pour les actions et les cibles.
- [Architecture](docs/ARCHITECTURE.md) : référence pour les couches et les protections.
- [Roadmap](docs/ROADMAP.md) : cadrage historique.
- [Ton et communication](docs/modules/CHATBOX_MODULE.md).
- [Règles de contribution](AGENTS.md).

La CI GitHub Actions Windows est la référence de build et de distribution. La présence de cette documentation ne constitue pas une attestation de réussite d'un run.

## Licence

Virgil 2.0 est distribué sous licence [GPL-3.0](LICENSE).
