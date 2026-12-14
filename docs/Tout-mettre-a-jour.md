# Tout mettre à jour — aperçu local après alpha.22

Le bouton prépare un plan. On peut le lire puis annuler sans lancer d’installation.
La confirmation est à usage unique et liée à la sélection. Le contrôle final n’installe
rien. Les nouvelles offres attendent une autre analyse. Le bilan par élément est
conservé dans l’historique existant ; aucun envoi automatique.

## Périmètre

- WinGet : paquet identifié sur winget ou msstore, version cible fixée et relecture
  avant/après par identifiant et source (portée si disponible). Ni passe globale,
  ni forçage, ni inclusion des épinglages. Une version inconnue, une source défaillante,
  une offre disparue ou une incompatibilité MSI/MSIX/EXE ne prouvent pas le succès.
  Pour PowerShell, suivre la [procédure Microsoft](https://learn.microsoft.com/powershell/scripting/install/installing-powershell-on-windows).
  Les logiciels sans correspondance passent par leur éditeur. Pour les navigateurs,
  vérifier « À propos » et relancer manuellement si demandé.
- Windows Update / Microsoft Update : le plan contient les identifiants, révisions et
  catégories proposés par WUA. Une inscription à Microsoft Update ne valide pas tous
  les produits : refaire l’analyse après inscription. Les mises à niveau Windows et
  offres facultatives exigent un choix. Le processus élevé refuse les catégories
  globales dans cette séquence, vérifie le point de restauration et exige un résultat
  individuel. Un redémarrage reste manuel. Une installation commencée peut se
  terminer après une annulation. Aucun retour arrière global n’est garanti.
- Defender : Update-MpSignature concerne les signatures. Les versions moteur et
  plateforme sont observées, sans promesse de dernière version. Consulter Windows
  Update pour la plateforme.
- Store : inventaire MSIX du compte courant, pas de preuve sur toute la bibliothèque
  ni ses dépendances. Ouvrir Téléchargements dans le Store. Aucune API privée.
- Steam : chemins Valve, App Paths, commande URI reconnue ou emplacements locaux,
  signature Valve obligatoire. Fichiers des bibliothèques et builds locaux uniquement.
  Pas de relance pour un inventaire vide ou incomplet. La file, la connexion et les
  téléchargements restent sous le contrôle de Steam. Autres lanceurs : mise à jour
  du client si identifié, jeux à vérifier dans le lanceur. Aucune fermeture forcée.
- Pilotes : offres WUA ou consultation de l’outil constructeur. Les versions locales
  ne prouvent pas qu’un paquet Web est adapté au modèle. Ni flash BIOS/UEFI, ni
  firmware automatique. Aucun téléchargement de pilote depuis les liens affichés.
- WanGP : le contrôle d’activité avant installation et entre étapes est conservateur.
  Ce n’est pas un verrou système : ne pas démarrer une génération pendant une opération
  externe déjà engagée. La détection repose sur le nom et les arguments visibles.

## Validation sans installation

Les tests FrozenUpdateTests, D2SingleChannelTests et UpdatesSequenceViewModelTests
utilisent des processus, réponses WUA, manifestes, confirmations et historiques simulés.
Les tests de commande passent par RunAllCommand, pas par l’écran de Virgil installé.
À contrôler séparément sur une machine de recette : dépendances exactes de la solution,
libellés WinGet localisés, signature et session Steam, disponibilité WUA selon les
stratégies, UAC, restauration, redémarrage en attente et relecture après redémarrage.
Ne pas effectuer ces essais sur une machine en cours de génération.
