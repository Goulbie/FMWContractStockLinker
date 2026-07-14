using BepInEx;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using System;
using System.Reflection;
using System.Collections.Generic;
using Assets.Scripts.Market;

namespace FMWContractStockLinker
{
    [BepInPlugin(PluginGUID, PluginName, PluginVersion)]
    public class FMWContractStockLinker : BaseUnityPlugin
    {
        public const string PluginGUID = "com.skunk.fmw.contractstocklinker";
        public const string PluginName = "FMW Contract Stock Linker";
        public const string PluginVersion = "1.0.0";

        public static readonly FieldInfo AnimalItemUIField = typeof(AnimalSmartItemUI).GetField("AnimalItemUI", BindingFlags.NonPublic | BindingFlags.Instance);
        public static readonly FieldInfo ExpirationDateTextField = typeof(ContractItemUI).GetField("ExpirationDateText", BindingFlags.NonPublic | BindingFlags.Instance);
        public static readonly FieldInfo ContractField = typeof(ContractItemUI).GetField("_contract", BindingFlags.NonPublic | BindingFlags.Instance);
        public static readonly FieldInfo SmartContractField = typeof(ContractSmartItemUI).GetField("Contract", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

        // Champs de MessagesManager pour vérifier l'initialisation complète de l'UI
        public static readonly FieldInfo ButtonShowOnMapField = typeof(MessagesManager).GetField("ButtonShowOnMap", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        public static readonly FieldInfo ButtonOkField = typeof(MessagesManager).GetField("ButtonOk", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        public static readonly FieldInfo TextField = typeof(MessagesManager).GetField("Text", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

        // Champs privés de ProductionBuilding pour l'accès aux index de production actifs
        public static readonly FieldInfo ProductionNumberLine1Field = typeof(ProductionBuilding).GetField("_productionNumberLine1", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
        public static readonly FieldInfo ProductionNumberLine2Field = typeof(ProductionBuilding).GetField("_productionNumberLine2", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);

        public static BepInEx.Configuration.ConfigEntry<bool> AutoSwitchEnabled;
        public static BepInEx.Configuration.ConfigEntry<bool> AutoSwitchNotifications;

        private static HashSet<string> notifiedContracts = new HashSet<string>();

        // Configuration du AutoSwitch (Utilisation de Tuple pour compatibilité C# 5)
        public static bool isAutoSwitching = false;
        public static Dictionary<int, Tuple<int, int>> preferredRecipes = new Dictionary<int, Tuple<int, int>>();

        // Cache des stocks sous forme de structure pour conserver la robustesse de AreResourcesEqual sans collision de dictionnaire
        public struct StoredResourceInfo
        {
            public Resource Resource;
            public float Amount;
        }

        private static List<StoredResourceInfo> cachedStoredList = new List<StoredResourceInfo>();
        private static float cacheLifetime = 0.25f; // Durée de vie du cache en secondes
        private static float lastCacheTime = -100f;

        private void Awake()
        {
            Logger.LogInfo("Plugin " + PluginName + " Version " + PluginVersion + " is loaded!");

            AutoSwitchEnabled = Config.Bind("AutoSwitch", "Enabled", true, "Activer le basculement automatique des recettes de production en cas de panne sèche d'ingrédients.");
            AutoSwitchNotifications = Config.Bind("AutoSwitch", "Notifications", true, "Afficher une notification en jeu lors du basculement d'une recette.");

            var harmony = new Harmony(PluginGUID);
            try
            {
                harmony.PatchAll();
                Logger.LogInfo("Harmony patches applied successfully!");
            }
            catch (Exception ex)
            {
                Logger.LogError("Failed to apply patches: " + ex.Message + "\n" + ex.StackTrace);
            }
            
            // Log target method resolution for Lambda Patch
            var target = TradingManagerModal_Lambda_Patch.TargetMethod();
            if (target == null)
            {
                Logger.LogError("CRITICAL: TargetMethod for Lambda Patch was NOT found!");
            }
            else
            {
                Logger.LogInfo("SUCCESS: TargetMethod for Lambda Patch found: " + target.DeclaringType.FullName + "::" + target.Name);
            }
        }

        public static void ClearNotifiedContracts()
        {
            notifiedContracts.Clear();
            preferredRecipes.Clear();
            UnityEngine.Debug.Log("[FMW Mod] Listes de suivi réinitialisées.");
        }

        public static void EnsureCacheUpdated()
        {
            if (Time.time - lastCacheTime >= cacheLifetime)
            {
                RefreshStockCache();
                lastCacheTime = Time.time;
            }
        }

        public static void RefreshStockCache()
        {
            cachedStoredList.Clear();
            if (LogisticManager.Instance == null) return;

            try
            {
                // Diagnostic des bâtiments stockant du fumier ou lisier
                if (LogisticManager.Instance.Buildings != null)
                {
                    foreach (var b in LogisticManager.Instance.Buildings)
                    {
                        if (b == null || b.StoredResources == null) continue;
                        var dict = b.StoredResources.AsResourceDictionary;
                        if (dict == null) continue;
                        foreach (var kvp in dict)
                        {
                            if (kvp.Key != null && kvp.Key.LocalizedName != null && (kvp.Key.LocalizedName.Contains("Fumier") || kvp.Key.LocalizedName.Contains("Lisier") || kvp.Key.LocalizedName.Contains("Laine")))
                            {
                                UnityEngine.Debug.Log("[FMW Debug Building] Bâtiment: " + b.Name + " | Type: " + b.GetType().FullName + " | IsWarehouse: " + b.StoredResources.IsWarehouse + " | IsGlobal: " + b.StoredResources.IsGlobalLogisticStorage + " | Stock: " + kvp.Value + " | ResName: " + kvp.Key.name);
                            }
                        }
                    }
                }

                // 1. Récupérer le stock du Centre de logistique principal
                var globalStored = LogisticManager.Instance.StoredResources;
                if (globalStored != null && globalStored.StoredResourcesList != null)
                {
                    foreach (var stored in globalStored.StoredResourcesList)
                    {
                        if (stored != null && stored.Resource != null)
                        {
                            cachedStoredList.Add(new StoredResourceInfo
                            {
                                Resource = stored.Resource,
                                Amount = stored.Amount
                            });
                        }
                    }
                }

                // 2. Parcourir tous les bâtiments de stockage du jeu pour y ajouter leurs stocks (Warehouses, Manure Heaps, etc.)
                if (LogisticManager.Instance.Buildings != null)
                {
                    foreach (var b in LogisticManager.Instance.Buildings)
                    {
                        if (b == null || b.StoredResources == null) continue;

                        // Vérifier si c'est un stockage de type "entrepôt" (IsWarehouse) ou s'il s'agit d'un bâtiment de type entrepôt connu
                        bool isStorage = b.StoredResources.IsWarehouse || b is WarehouseBuilding;
                        if (!isStorage) continue;

                        var list = b.StoredResources.StoredResourcesList;
                        if (list != null)
                        {
                            foreach (var stored in list)
                            {
                                if (stored != null && stored.Resource != null && stored.Amount > 0f)
                                {
                                    // Ajouter au cache global
                                    cachedStoredList.Add(new StoredResourceInfo
                                    {
                                        Resource = stored.Resource,
                                        Amount = stored.Amount
                                    });
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogError("[FMW Mod] Erreur RefreshStockCache : " + ex.Message);
            }
        }

        public static bool AreResourcesEqual(Resource a, Resource b)
        {
            if (a == null || b == null) return false;
            if (a == b) return true;

            // Une ressource BIO et non-BIO sont différentes même si elles portent le même nom
            if (a.IsOrganic != b.IsOrganic) return false;

            try
            {
                // Comparaison par nom d'asset unique nettoyé
                string nameA = a.name.Replace("(Clone)", "").Trim();
                string nameB = b.name.Replace("(Clone)", "").Trim();
                if (nameA.Equals(nameB, StringComparison.OrdinalIgnoreCase))
                    return true;

                // Comparaison par DisplayName
                if (!string.IsNullOrEmpty(a.DisplayName) && !string.IsNullOrEmpty(b.DisplayName))
                {
                    if (a.DisplayName.Equals(b.DisplayName, StringComparison.OrdinalIgnoreCase))
                        return true;
                }

                // Comparaison par LocalizedName
                if (!string.IsNullOrEmpty(a.LocalizedName) && !string.IsNullOrEmpty(b.LocalizedName))
                {
                    if (a.LocalizedName.Equals(b.LocalizedName, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch {}

            return false;
        }

        public static float GetGlobalStock(Resource resource)
        {
            EnsureCacheUpdated();
            if (resource == null) return 0f;

            float total = 0f;
            for (int i = 0; i < cachedStoredList.Count; i++)
            {
                if (AreResourcesEqual(cachedStoredList[i].Resource, resource))
                {
                    total += cachedStoredList[i].Amount;
                }
            }

            return total;
        }

        public static void CheckForNewReadyContracts()
        {
            if (MarketManager.Instance == null || MarketManager.Instance.TradingPartners == null || MessagesManager.Instance == null)
                return;

            if (ButtonShowOnMapField == null || ButtonOkField == null || TextField == null)
                return;

            try
            {
                var btnShowOnMap = ButtonShowOnMapField.GetValue(MessagesManager.Instance);
                var btnOk = ButtonOkField.GetValue(MessagesManager.Instance);
                var txt = TextField.GetValue(MessagesManager.Instance);

                if (btnShowOnMap == null || btnOk == null || txt == null)
                    return; 

                HashSet<string> currentReadyContracts = new HashSet<string>();

                foreach (var partner in MarketManager.Instance.TradingPartners)
                {
                    if (partner == null) continue;

                    // 1. Contrats Disponibles
                    if (partner.AvailableSellContracts != null)
                    {
                        foreach (var contract in partner.AvailableSellContracts)
                        {
                            if (contract == null || contract.Resource == null || contract.IsExpired) continue;

                            string contractKey = contract.ContractID.ToString() + "_avail";
                            float stock = GetGlobalStock(contract.Resource);
                            bool isReady = stock >= contract.ResourceAmount;

                            if (isReady)
                            {
                                currentReadyContracts.Add(contractKey);
                                if (!notifiedContracts.Contains(contractKey))
                                {
                                    string msg = "<color=#2E7D32><b>★ Nouveau contrat complétable !</b></color>\nVous pouvez livrer <color=#1565C0><b>" + contract.ResourceAmount + " " + contract.Resource.LocalizedName + "</b></color> à " + partner.DisplayName + ".";
                                    MessagesManager.Instance.AddMessage(true, msg, true, null, true);
                                    notifiedContracts.Add(contractKey);
                                }
                            }
                        }
                    }

                    // 2. Contrats Actifs
                    if (partner.ActiveSellContracts != null)
                    {
                        foreach (var contract in partner.ActiveSellContracts)
                        {
                            if (contract == null || contract.Resource == null || contract.IsExpired) continue;

                            string contractKey = contract.ContractID.ToString() + "_active";
                            float remainingAmount = contract.ResourceAmount - contract.DeliveredAmount;
                            float stock = GetGlobalStock(contract.Resource);
                            bool isReady = stock >= remainingAmount && remainingAmount > 0;

                            if (isReady)
                            {
                                currentReadyContracts.Add(contractKey);
                                if (!notifiedContracts.Contains(contractKey))
                                {
                                    string msg = "<color=#2E7D32><b>★ Contrat actif prêt à être complété !</b></color>\nVous pouvez livrer les <color=#1565C0><b>" + remainingAmount + " " + contract.Resource.LocalizedName + "</b></color> restants à " + partner.DisplayName + ".";
                                    MessagesManager.Instance.AddMessage(true, msg, true, null, true);
                                    notifiedContracts.Add(contractKey);
                                }
                            }
                        }
                    }
                }

                // Nettoyage des contrats qui ne sont plus prêts ou qui ont été complétés
                List<string> toRemove = new List<string>();
                foreach (var key in notifiedContracts)
                {
                    if (!currentReadyContracts.Contains(key))
                    {
                        toRemove.Add(key);
                    }
                }
                foreach (var key in toRemove)
                {
                    notifiedContracts.Remove(key);
                }
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogError("[FMW Mod] Erreur CheckForNewReadyContracts : " + ex.Message + "\n" + ex.StackTrace);
            }
        }

        public struct ContractCheckResult
        {
            public bool HasContract;
            public bool StockSufficient;
            public float RequiredAmount;
            public string StatusText;
        }

        public static ContractCheckResult CheckContractsForResource(Resource resource, float stockAmount)
        {
            ContractCheckResult result = new ContractCheckResult();
            if (MarketManager.Instance == null || MarketManager.Instance.TradingPartners == null || resource == null)
                return result;

            float requiredActive = 0f;
            float requiredAvailable = 0f;

            try
            {
                foreach (var partner in MarketManager.Instance.TradingPartners)
                {
                    if (partner == null) continue;

                    if (partner.ActiveSellContracts != null)
                    {
                        foreach (var contract in partner.ActiveSellContracts)
                        {
                            if (contract != null && contract.Resource != null && AreResourcesEqual(contract.Resource, resource) && !contract.IsExpired)
                            {
                                requiredActive += (contract.ResourceAmount - contract.DeliveredAmount);
                            }
                        }
                    }

                    if (partner.AvailableSellContracts != null)
                    {
                        foreach (var contract in partner.AvailableSellContracts)
                        {
                            if (contract != null && contract.Resource != null && AreResourcesEqual(contract.Resource, resource) && !contract.IsExpired)
                            {
                                requiredAvailable += contract.ResourceAmount;
                            }
                        }
                    }
                }

                if (requiredActive > 0f)
                {
                    result.HasContract = true;
                    result.RequiredAmount = requiredActive;
                    result.StockSufficient = stockAmount >= requiredActive;
                    
                    if (result.StockSufficient)
                        result.StatusText = "Compléter le contrat (Stock suffisant)";
                    else
                        result.StatusText = "Ressource requise pour un contrat actif (Stock insuffisant)";
                }
                else if (requiredAvailable > 0f)
                {
                    result.HasContract = true;
                    result.RequiredAmount = requiredAvailable;
                    result.StockSufficient = stockAmount >= requiredAvailable;
                    
                    if (result.StockSufficient)
                        result.StatusText = "Contrat disponible (Stock suffisant)";
                    else
                        result.StatusText = "Ressource requise pour un contrat disponible (Stock insuffisant)";
                }
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogError("[FMW Mod] Erreur lors de la vérification des contrats : " + ex.Message);
            }

            return result;
        }

        public static void UpdateVisuals(AnimalSmartItemUI instance)
        {
            if (instance == null || instance.Resource == null || AnimalItemUIField == null) return;

            try
            {
                AnimalItemUI animalItemUI = AnimalItemUIField.GetValue(instance) as AnimalItemUI;
                if (animalItemUI == null) return;

                var resource = instance.Resource;
                float globalStock = GetGlobalStock(resource);
                var contractInfo = CheckContractsForResource(resource, globalStock);

                Image rootImage = instance.GetComponent<Image>();
                if (rootImage != null)
                {
                    if (contractInfo.HasContract)
                    {
                        rootImage.color = contractInfo.StockSufficient 
                            ? new Color(0.2f, 0.8f, 0.2f, 0.4f)
                            : new Color(0.9f, 0.6f, 0.1f, 0.4f);
                    }
                    else
                    {
                        rootImage.color = Color.white;
                    }
                }

                if (animalItemUI.ResourceTextParent != null)
                {
                    if (contractInfo.HasContract)
                    {
                        animalItemUI.ResourceTextParent.color = contractInfo.StockSufficient 
                            ? new Color(0.2f, 0.8f, 0.2f, 0.4f) 
                            : new Color(0.9f, 0.6f, 0.1f, 0.4f);
                    }
                    else
                    {
                        animalItemUI.ResourceTextParent.color = Color.white;
                    }
                }
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogError("[FMW Mod] Erreur dans la mise à jour visuelle : " + ex.Message);
            }
        }

        // --- METHODES DE PRODUCTION AUTOMATIQUE (AUTOSWITCH) ---

        public static float GetLocalStock(StoredResources stored, Resource resource)
        {
            if (stored == null || resource == null) return 0f;
            var dict = stored.AsResourceDictionary;
            if (dict == null) return 0f;

            float total = 0f;
            foreach (var kvp in dict)
            {
                if (AreResourcesEqual(kvp.Key, resource))
                {
                    total += kvp.Value;
                }
            }
            return total;
        }

        public static bool IsRecipeStuck(ProductionBuilding building, AdvancedProduction recipe)
        {
            if (recipe == null || recipe.ResourcesNeeded == null || recipe.ResourcesNeeded.Count == 0)
                return true;

            foreach (var rq in recipe.ResourcesNeeded)
            {
                if (rq == null || rq.Resource == null) continue;

                float localStock = GetLocalStock(building.StoredResources, rq.Resource);
                float globalStock = GetGlobalStock(rq.Resource);

                if (localStock < rq.Amount && globalStock < rq.Amount)
                {
                    // L'ingrédient est absent en local ET en global : la recette est bloquée
                    return true;
                }
            }

            return false;
        }

        public static bool IsRecipeOrganic(AdvancedProduction recipe)
        {
            if (recipe == null) return false;

            // Tenter de déterminer via le produit de sortie
            if (recipe.ResourcesProduced != null && recipe.ResourcesProduced.Count > 0)
            {
                var rq = recipe.ResourcesProduced[0];
                if (rq != null && rq.Resource != null)
                {
                    return rq.Resource.IsOrganic;
                }
            }

            // Tenter de déterminer via les ingrédients
            if (recipe.ResourcesNeeded != null && recipe.ResourcesNeeded.Count > 0)
            {
                var rq = recipe.ResourcesNeeded[0];
                if (rq != null && rq.Resource != null)
                {
                    return rq.Resource.IsOrganic;
                }
            }

            return false;
        }

        public static int FindFallbackRecipe(ProductionBuilding building, List<AdvancedProduction> available, int preferredIndex)
        {
            bool prefIsOrganic = IsRecipeOrganic(available[preferredIndex]);

            for (int i = 0; i < available.Count; i++)
            {
                if (i == preferredIndex) continue;

                // Restriction stricte de basculement : le bio reste bio, le non-bio reste non-bio !
                if (IsRecipeOrganic(available[i]) != prefIsOrganic) continue;

                if (!IsRecipeStuck(building, available[i]))
                {
                    return i;
                }
            }
            return -1;
        }

        public static string GetRecipeName(AdvancedProduction recipe)
        {
            if (recipe == null) return "Inconnu";
            if (recipe.ResourcesProduced != null && recipe.ResourcesProduced.Count > 0)
            {
                var rq = recipe.ResourcesProduced[0];
                if (rq != null && rq.Resource != null)
                {
                    return rq.Resource.LocalizedName;
                }
            }
            return recipe.ResourceProducedName;
        }

        public static void NotifyAutoSwitch(ProductionBuilding building, string lineName, string recipeName, string reason)
        {
            if (MessagesManager.Instance == null || !AutoSwitchNotifications.Value) return;
            try
            {
                string msg = "<color=#E65100><b>★ Auto-Switch (" + lineName + ") !</b></color>\nBâtiment <b>" + building.Name + "</b> : basculé sur <color=#1565C0><b>" + recipeName + "</b></color> (" + reason + ").";
                MessagesManager.Instance.AddMessage(true, msg, true, null, true);
            }
            catch {}
        }

        public static void CheckAndAutoSwitchRecipes(ProductionBuilding building)
        {
            if (building == null || !AutoSwitchEnabled.Value) return;

            int buildingId = building.GetInstanceID();
            var available = building.GetAvailableAdvancedProductions;
            if (available == null || available.Count == 0) return;

            // Récupérer les indices depuis les champs privés
            int cur1 = (int)ProductionNumberLine1Field.GetValue(building);
            int cur2 = building.HasLine2 ? (int)ProductionNumberLine2Field.GetValue(building) : -1;

            Tuple<int, int> prefs;
            if (!preferredRecipes.TryGetValue(buildingId, out prefs))
            {
                prefs = new Tuple<int, int>(cur1, cur2);
                preferredRecipes[buildingId] = prefs;
            }

            // GESTION LIGNE 1
            int pref1 = prefs.Item1;
            if (pref1 >= 0 && pref1 < available.Count)
            {
                bool pref1Stuck = IsRecipeStuck(building, available[pref1]);

                if (cur1 != pref1 && !pref1Stuck)
                {
                    // Les ingrédients de la recette préférée sont revenus !
                    isAutoSwitching = true;
                    building.SetCurrentProductionPrefab(pref1, -1, false);
                    isAutoSwitching = false;

                    NotifyAutoSwitch(building, "Ligne 1", GetRecipeName(available[pref1]), "Ingrédients disponibles");
                    UnityEngine.Debug.Log("[FMW Mod AutoSwitch] Ligne 1 restaurée vers recette préférée " + available[pref1].ResourceProducedName);
                }
                else if (cur1 == pref1 && pref1Stuck)
                {
                    // Panne sèche sur la recette préférée, recherche d'un fallback
                    int fallback = FindFallbackRecipe(building, available, pref1);
                    if (fallback >= 0 && fallback != cur1)
                    {
                        isAutoSwitching = true;
                        building.SetCurrentProductionPrefab(fallback, -1, false);
                        isAutoSwitching = false;

                        NotifyAutoSwitch(building, "Ligne 1", GetRecipeName(available[fallback]), "Ingrédients épuisés");
                        UnityEngine.Debug.Log("[FMW Mod AutoSwitch] Ligne 1 basculée vers fallback " + available[fallback].ResourceProducedName);
                    }
                }
            }

            // GESTION LIGNE 2
            if (building.HasLine2)
            {
                int pref2 = prefs.Item2;
                if (pref2 >= 0 && pref2 < available.Count)
                {
                    bool pref2Stuck = IsRecipeStuck(building, available[pref2]);

                    if (cur2 != pref2 && !pref2Stuck)
                    {
                        isAutoSwitching = true;
                        building.SetCurrentProductionPrefab(-1, pref2, false);
                        isAutoSwitching = false;

                        NotifyAutoSwitch(building, "Ligne 2", GetRecipeName(available[pref2]), "Ingrédients disponibles");
                        UnityEngine.Debug.Log("[FMW Mod AutoSwitch] Ligne 2 restaurée vers recette préférée " + available[pref2].ResourceProducedName);
                    }
                    else if (cur2 == pref2 && pref2Stuck)
                    {
                        int fallback = FindFallbackRecipe(building, available, pref2);
                        if (fallback >= 0 && fallback != cur2)
                        {
                            isAutoSwitching = true;
                            building.SetCurrentProductionPrefab(-1, fallback, false);
                            isAutoSwitching = false;

                            NotifyAutoSwitch(building, "Ligne 2", GetRecipeName(available[fallback]), "Ingrédients épuisés");
                            UnityEngine.Debug.Log("[FMW Mod AutoSwitch] Ligne 2 basculée vers fallback " + available[fallback].ResourceProducedName);
                        }
                    }
                }
            }
        }
    }

    [HarmonyPatch(typeof(ContractItemUI), "SetDate")]
    public static class ContractItemUI_SetDate_Patch
    {
        public static void Postfix(ContractItemUI __instance, ContractModel contract, bool isBuy)
        {
            if (isBuy || contract == null || contract.Resource == null) return;

            try
            {
                Text expirationText = FMWContractStockLinker.ExpirationDateTextField.GetValue(__instance) as Text;
                if (expirationText != null)
                {
                    float globalStock = FMWContractStockLinker.GetGlobalStock(contract.Resource);
                    
                    string colorTag = globalStock >= contract.ResourceAmount ? "#2E7D32" : "#C62828";
                    string statusSuffix = globalStock >= contract.ResourceAmount ? " (Prêt !)" : "";
                    
                    expirationText.text += "\n<color=" + colorTag + "><b>★ En stock : " + globalStock + " / " + contract.ResourceAmount + statusSuffix + "</b></color>";

                    Image bgImage = __instance.GetComponent<Image>();
                    if (bgImage != null)
                    {
                        if (globalStock >= contract.ResourceAmount)
                        {
                            bgImage.color = new Color(0.2f, 0.8f, 0.2f, 0.15f);
                        }
                        else if (globalStock > 0f)
                        {
                            bgImage.color = new Color(0.9f, 0.6f, 0.1f, 0.1f);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogError("[FMW Mod] Erreur SetDate patch : " + ex.Message);
            }
        }
    }

    // Tri des contrats disponibles lors de leur création (Préfixe pour trier la liste backend)
    [HarmonyPatch(typeof(TradingManagerModal), "CreateAvailableContractItem")]
    public static class TradingManagerModal_CreateAvailableContractItem_Patch
    {
        public static void Prefix()
        {
            if (MarketManager.Instance == null || MarketManager.Instance.TradingPartners == null)
                return;

            try
            {
                foreach (var partner in MarketManager.Instance.TradingPartners)
                {
                    if (partner == null || partner.AvailableSellContracts == null) continue;

                    partner.AvailableSellContracts.Sort((a, b) =>
                    {
                        if (a == null || b == null || a.Resource == null || b.Resource == null) return 0;

                        float stockA = FMWContractStockLinker.GetGlobalStock(a.Resource);
                        float stockB = FMWContractStockLinker.GetGlobalStock(b.Resource);

                        bool aReady = stockA >= a.ResourceAmount;
                        bool bReady = stockB >= b.ResourceAmount;

                        if (aReady && !bReady) return -1;
                        if (!aReady && bReady) return 1;
                        return 0;
                    });
                }
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogError("[FMW Mod] Erreur de tri AvailableSellContracts : " + ex.Message);
            }
        }
    }

    // Tri des contrats actifs lors de leur création (Préfixe pour trier la liste backend)
    [HarmonyPatch(typeof(TradingManagerModal), "CreateActiveContractItem")]
    public static class TradingManagerModal_CreateActiveContractItem_Patch
    {
        public static void Prefix()
        {
            if (MarketManager.Instance == null || MarketManager.Instance.TradingPartners == null)
                return;

            try
            {
                foreach (var partner in MarketManager.Instance.TradingPartners)
                {
                    if (partner == null || partner.ActiveSellContracts == null) continue;

                    partner.ActiveSellContracts.Sort((a, b) =>
                    {
                        if (a == null || b == null || a.Resource == null || b.Resource == null) return 0;

                        float stockA = FMWContractStockLinker.GetGlobalStock(a.Resource);
                        float stockB = FMWContractStockLinker.GetGlobalStock(b.Resource);

                        float reqA = a.ResourceAmount - a.DeliveredAmount;
                        float reqB = b.ResourceAmount - b.DeliveredAmount;

                        bool aReady = stockA >= reqA && reqA > 0;
                        bool bReady = stockB >= reqB && reqB > 0;

                        if (aReady && !bReady) return -1;
                        if (!aReady && bReady) return 1;
                        return 0;
                    });
                }
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogError("[FMW Mod] Erreur de tri ActiveSellContracts : " + ex.Message);
            }
        }
    }

    // Détournement du filtre Linq de tri par défaut du jeu pour imposer les contrats prêts en haut
    [HarmonyPatch]
    public static class TradingManagerModal_Lambda_Patch
    {
        public static MethodBase TargetMethod()
        {
            var nestedType = typeof(TradingManagerModal).GetNestedType("<>c", BindingFlags.NonPublic | BindingFlags.Public);
            if (nestedType == null) return null;
            return nestedType.GetMethod("<CreateAvailableContractItem>b__48_0", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
        }

        public static bool Prefix(ContractModel item, ref bool __result)
        {
            if (item == null || item.Resource == null) return true;

            try
            {
                float stock = FMWContractStockLinker.GetGlobalStock(item.Resource);
                __result = stock >= item.ResourceAmount;
                return false; 
            }
            catch
            {
                return true; 
            }
        }
    }

    [HarmonyPatch(typeof(MarketManager), "Awake")]
    public static class MarketManager_Awake_Patch
    {
        public static void Postfix()
        {
            FMWContractStockLinker.ClearNotifiedContracts();
        }
    }

    [HarmonyPatch(typeof(MarketManager), "Update")]
    public static class MarketManager_Update_Patch
    {
        private static float checkCooldown = 2.0f;
        private static float checkTimer = 0f;

        public static void Postfix()
        {
            checkTimer += Time.deltaTime;
            if (checkTimer >= checkCooldown)
            {
                checkTimer = 0f;
                FMWContractStockLinker.CheckForNewReadyContracts();
            }
        }
    }

    [HarmonyPatch(typeof(TooltipInfo), "Add")]
    public static class TooltipInfo_Add_Patch
    {
        public static void Prefix(GameObject obj, ref string text)
        {
            if (obj == null || string.IsNullOrEmpty(text)) return;

            try
            {
                var smartItem = obj.GetComponentInParent<AnimalSmartItemUI>();
                if (smartItem != null && smartItem.Resource != null)
                {
                    var resource = smartItem.Resource;
                    float globalStock = FMWContractStockLinker.GetGlobalStock(resource);
                    var contractInfo = FMWContractStockLinker.CheckContractsForResource(resource, globalStock);

                    if (contractInfo.HasContract)
                    {
                        text += "\n\n-----------------------------";
                        string colorTag = contractInfo.StockSufficient ? "#4CAF50" : "#FF9800";
                        text += "\n<color=" + colorTag + "><b>★ " + contractInfo.StatusText + "</b></color>";
                        text += "\n<color=#B0BEC5>Requis : " + contractInfo.RequiredAmount + " | Global : " + globalStock + "</color>";
                    }
                }
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogError("[FMW Mod] Erreur dans le patch de TooltipInfo : " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(AnimalSmartItemUI), "SetAmount")]
    public static class AnimalSmartItemUI_SetAmount_Patch
    {
        public static void Postfix(AnimalSmartItemUI __instance)
        {
            FMWContractStockLinker.UpdateVisuals(__instance);
        }
    }

    [HarmonyPatch(typeof(AnimalSmartItemUI), "SetSupplyDemandAmount")]
    public static class AnimalSmartItemUI_SetSupplyDemandAmount_Patch
    {
        public static void Postfix(AnimalSmartItemUI __instance)
        {
            FMWContractStockLinker.UpdateVisuals(__instance);
        }
    }

    // --- PATCHS HARMONY POUR L'AUTOSWITCH DE PRODUCTION ---

    [HarmonyPatch(typeof(ProductionBuilding), "LateUpdate")]
    public static class ProductionBuilding_LateUpdate_Patch
    {
        private static float checkInterval = 4.0f; // Vérification toutes les 4 secondes par bâtiment
        private static Dictionary<int, float> lastCheckTimes = new Dictionary<int, float>();

        public static void Postfix(ProductionBuilding __instance)
        {
            if (__instance == null || !__instance.AdvancedProductionInitialized || !__instance.CanProduceOverall) return;

            int buildingId = __instance.GetInstanceID();
            float lastTime;
            if (lastCheckTimes.TryGetValue(buildingId, out lastTime))
            {
                if (Time.time - lastTime < checkInterval) return;
            }
            lastCheckTimes[buildingId] = Time.time;

            FMWContractStockLinker.CheckAndAutoSwitchRecipes(__instance);
        }
    }

    // Intercepter la sélection manuelle de la recette pour enregistrer le choix "préféré" du joueur
    [HarmonyPatch(typeof(ProductionBuilding), "SetCurrentProductionPrefab")]
    public static class ProductionBuilding_SetCurrentProductionPrefab_Patch
    {
        public static void Prefix(ProductionBuilding __instance, ref int productionNumberLine1, ref int productionNumberLine2, bool fromLoad)
        {
            if (__instance == null || FMWContractStockLinker.isAutoSwitching) return;

            int buildingId = __instance.GetInstanceID();

            // Récupérer les indices actuels depuis les champs privés
            int cur1 = (int)FMWContractStockLinker.ProductionNumberLine1Field.GetValue(__instance);
            int cur2 = __instance.HasLine2 ? (int)FMWContractStockLinker.ProductionNumberLine2Field.GetValue(__instance) : -1;

            Tuple<int, int> prefs;
            if (!FMWContractStockLinker.preferredRecipes.TryGetValue(buildingId, out prefs))
            {
                prefs = new Tuple<int, int>(cur1, cur2);
            }

            int newPref1 = prefs.Item1;
            int newPref2 = prefs.Item2;

            if (productionNumberLine1 >= 0)
            {
                newPref1 = productionNumberLine1;
            }
            if (productionNumberLine2 >= 0)
            {
                newPref2 = productionNumberLine2;
            }

            FMWContractStockLinker.preferredRecipes[buildingId] = new Tuple<int, int>(newPref1, newPref2);
            UnityEngine.Debug.Log("[FMW Mod AutoSwitch] Recette préférée enregistrée pour " + __instance.Name + " : L1=" + newPref1 + ", L2=" + newPref2 + " (Load: " + fromLoad + ")");
        }
    }

    // --- PATCH POUR PRENDRE EN COMPTE LES ENTREPOTS LORS DES LIVRAISONS ---

    [HarmonyPatch(typeof(ContractItemUI), "CheckForAdditionalResource")]
    public static class ContractItemUI_CheckForAdditionalResource_Patch
    {
        public static bool Prefix(ContractItemUI __instance, float value, bool isMax)
        {
            if (__instance == null || __instance.Contract == null || __instance.Contract.Resource == null)
                return true;

            try
            {
                // Mettre à jour le stock global (entrepôts compris)
                float globalResource = FMWContractStockLinker.GetGlobalStock(__instance.Contract.Resource);
                __instance.GetType().GetField("_globalResource", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(__instance, globalResource);

                float storedResource = (float)__instance.GetType().GetField("_storedResource", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(__instance);
                float unitsRemaining = (float)__instance.GetType().GetField("_unitsRemaining", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(__instance);
                bool checkedForUseGlobalResources = (bool)__instance.GetType().GetField("_checkedForUseGlobalResources", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(__instance);

                if (storedResource >= unitsRemaining)
                    return false; // Stock suffisant dans les Centres Logistiques

                if (checkedForUseGlobalResources)
                    return false; // Déjà proposé

                // Si aucun stock dans les entrepôts non plus, inutile de proposer le popup
                if (globalResource <= 0f)
                    return false;

                // Marquer comme vérifié pour éviter les popups répétés à chaque frame
                __instance.GetType().GetField("_checkedForUseGlobalResources", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(__instance, true);

                // Déclencher le modal standard du jeu pour poser la question (il contient déjà les traductions)
                QuestionModal.Choose(
                    "UseWarehouseResourcesQuestionHeader",
                    "UseWarehouseResourcesQuestionBody",
                    new Action<string>((btnName) => {
                        var method = typeof(ContractItemUI).GetMethod("TakeGlobalResourcesIntoConsideration", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Public);
                        if (method != null)
                        {
                            method.Invoke(__instance, new object[] { value, isMax });
                        }
                    }),
                    null,
                    true,
                    false,
                    false,
                    null
                );

                return false; // Court-circuiter la méthode d'origine restrictive
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogError("[FMW Mod] Erreur dans le patch CheckForAdditionalResource : " + ex.Message);
                return true; // En cas de problème, laisser tourner la méthode d'origine
            }
        }
    }
}
