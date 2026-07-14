# FMW Contract Stock Linker & Auto-Switch Mod

Ce mod pour *Farm Manager World* améliore l'interface des contrats et ajoute un système intelligent de basculement automatique de recettes (Auto-Switch) pour vos usines de graines et de plants.

## Fonctionnalités

1. **Affichage des stocks réels** : Affiche les stocks réels de la ferme directement sur les fiches des contrats, en scannant l'ensemble de vos centres logistiques, entrepôts, silos, silos à ensilage, tas de fumier et fosses à lisier.
2. **Tri intelligent stable et sans lag** : Les contrats que vous pouvez compléter ou accepter immédiatement sont triés automatiquement tout en haut de la liste.
3. **Notifications en jeu** : Vous alerte via des messages en jeu lorsqu'un contrat devient réalisable grâce à l'évolution de vos stocks.
4. **Auto-Switch de production** :
   - Si les ingrédients d'une ligne de production active s'épuisent (0 local + 0 global), le mod cherche une autre recette disponible dans le bâtiment ayant des ingrédients en stock et bascule automatiquement dessus.
   - **Ségrégation Bio** : Les lignes de production Bio ne basculent que sur d'autres recettes Bio, et les lignes standard que sur du standard.
   - **Mémoire de préférence** : Dès que l'ingrédient de la recette initialement configurée redevient disponible (achat, récolte), l'usine y revient automatiquement.

## Installation

1. Téléchargez et installez **BepInEx 5 (x64)** pour *Farm Manager World*.
2. Téléchargez le fichier `FMWContractStockLinker.dll` généré par ce projet.
3. Placez-le dans le dossier `Steam\steamapps\common\Farm Manager World\BepInEx\plugins\`.
4. Lancez le jeu !
