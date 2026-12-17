using System;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using SettlementAutomationCore;

namespace SmithingOptimizer
{
    public class CraftingDesignCandidate
    {
        public CraftingPiece Blade { get; set; } = null!;
        public CraftingPiece Guard { get; set; } = null!;
        public CraftingPiece Grip { get; set; } = null!;
        public CraftingPiece Pommel { get; set; } = null!;
        public CraftingTemplate? Template { get; set; }

        public int BladeScale { get; set; } = 100;
        public int GuardScale { get; set; } = 100;
        public int GripScale { get; set; } = 100;
        public int PommelScale { get; set; } = 100;

        public float Score { get; set; }
        public int Value { get; set; }
        public int SmithingXp { get; set; }
        public int MaxDamage { get; set; }
        public int Difficulty { get; set; }
        public int StaminaCost { get; set; }
        public int MaterialReferenceValue { get; set; }
        public float QualityChance { get; set; }
        public float OrderCompletionChance { get; set; }
        public bool UsesExpectedQualityScore { get; set; }
        public int[] MaterialCosts { get; set; } = new int[9];
    }

    public sealed class OptimizationRunResult
    {
        public CraftingDesignCandidate? Current { get; }
        public CraftingDesignCandidate? Best { get; }
        public bool ExpectedQualityScoringDisabled { get; }
        public bool OrderEvaluationUnavailable { get; }

        public OptimizationRunResult(CraftingDesignCandidate? current, CraftingDesignCandidate? best, bool expectedQualityScoringDisabled = false, bool orderEvaluationUnavailable = false)
        {
            Current = current;
            Best = best;
            ExpectedQualityScoringDisabled = expectedQualityScoringDisabled;
            OrderEvaluationUnavailable = orderEvaluationUnavailable;
        }
    }

    public class OptimizerEngine
    {
        private const int MaximumPartPasses = 3;
        private const int MaximumSliderPasses = 3;
        // This is the MVID of the CampaignSystem assembly supported by this release.
        // The quality helper is private, so do not silently use it after a game update.
        private static readonly Guid SupportedCampaignSystemMvid = new Guid("99bbf418-c6b6-48b0-9a72-623c629df3fb");
        private static readonly MethodInfo? ModifierQualityProbabilitiesMethod = typeof(DefaultSmithingModel).GetMethod(
            "GetModifierQualityProbabilities", BindingFlags.Instance | BindingFlags.NonPublic,
            null, new[] { typeof(WeaponDesign), typeof(Hero) }, null);
        private static readonly PropertyInfo? EquipmentElementItemValueProperty = typeof(EquipmentElement).GetProperty(
            "ItemValue", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo? CurrentItemModifierField = typeof(CraftingCampaignBehavior).GetField(
            "_currentItemModifier", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo? GetOrderResultMethod = typeof(CraftingCampaignBehavior).GetMethod(
            "GetOrderResult", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly MethodInfo? InitializePreCraftedWeaponMethod = typeof(Crafting).GetMethod(
            "InitializePreCraftedWeaponOnLoad", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly bool ExpectedQualityScoringAvailable = IsExpectedQualityScoringAvailable();
        private static bool _expectedQualityCompatibilityLogged;

        public static OptimizationRunResult Optimize(
            Crafting craftingLogic,
            Hero crafter,
            CraftingTemplate template,
            bool limitToInventory,
            OptimizationGoal goal,
            OptimizationEfficiency efficiency,
            MinimumCraftQuality damageMinimumQuality,
            int damageMinimumQualityChance)
        {
            damageMinimumQualityChance = Math.Max(0, Math.Min(100, damageMinimumQualityChance));
            bool usesDamageQualityModel = goal == OptimizationGoal.Damage;
            bool expectedQualityScoringDisabled = (goal == OptimizationGoal.SellValue || usesDamageQualityModel) && !ExpectedQualityScoringAvailable;
            var behavior = Campaign.Current.GetCampaignBehavior<CraftingCampaignBehavior>();
            if (behavior == null || craftingLogic == null || crafter == null || template == null)
                return new OptimizationRunResult(null, null, expectedQualityScoringDisabled);

            // 1. Gather player's available materials
            int[] availableMaterials = new int[9];
            var smithingModel = Campaign.Current.Models.SmithingModel;
            if (limitToInventory)
            {
                var roster = MobileParty.MainParty.ItemRoster;
                for (int i = 0; i < 9; i++)
                {
                    var matType = (CraftingMaterials)i;
                    var matItem = smithingModel.GetCraftingMaterialItem(matType);
                    availableMaterials[i] = matItem != null ? roster.GetItemNumber(matItem) : 0;
                }
            }

            // Identify usable pieces in the selected template only.
            List<CraftingPiece> blades = template.IsPieceTypeUsable(CraftingPiece.PieceTypes.Blade)
                ? GetOpenedPieces(template, CraftingPiece.PieceTypes.Blade, behavior)
                : new List<CraftingPiece> { GetInvalidPiece(CraftingPiece.PieceTypes.Blade) };

            List<CraftingPiece> guards = template.IsPieceTypeUsable(CraftingPiece.PieceTypes.Guard)
                ? GetOpenedPieces(template, CraftingPiece.PieceTypes.Guard, behavior)
                : new List<CraftingPiece> { GetInvalidPiece(CraftingPiece.PieceTypes.Guard) };

            List<CraftingPiece> grips = template.IsPieceTypeUsable(CraftingPiece.PieceTypes.Handle)
                ? GetOpenedPieces(template, CraftingPiece.PieceTypes.Handle, behavior)
                : new List<CraftingPiece> { GetInvalidPiece(CraftingPiece.PieceTypes.Handle) };

            List<CraftingPiece> pommels = template.IsPieceTypeUsable(CraftingPiece.PieceTypes.Pommel)
                ? GetOpenedPieces(template, CraftingPiece.PieceTypes.Pommel, behavior)
                : new List<CraftingPiece> { GetInvalidPiece(CraftingPiece.PieceTypes.Pommel) };

            var originalDesign = craftingLogic.CurrentWeaponDesign;
            {
            {
                var current = ReferenceEquals(originalDesign?.Template, template)
                    ? CreateCandidateFromDesign(originalDesign)
                    : null;
                CraftingDesignCandidate? scoredCurrent = null;
                if (current != null && IsCandidateEligible(current, template, behavior) &&
                    IsValid(current, limitToInventory, availableMaterials) &&
                    EvaluateCandidate(current, craftingLogic, crafter, template, goal, efficiency, damageMinimumQuality, damageMinimumQualityChance))
                    scoredCurrent = current;

                if (blades.Count == 0 || guards.Count == 0 || grips.Count == 0 || pommels.Count == 0)
                    return new OptimizationRunResult(scoredCurrent, null, expectedQualityScoringDisabled);

                CraftingDesignCandidate? best = null;
                if (scoredCurrent != null && (!limitToInventory || CanAfford(scoredCurrent.MaterialCosts, availableMaterials)))
                {
                    best = Clone(scoredCurrent);
                }
                else
                {
                    var seed = CreateLowestCostSeed(blades, guards, grips, pommels);
                    if (IsValid(seed, limitToInventory, availableMaterials) &&
                        EvaluateCandidate(seed, craftingLogic, crafter, template, goal, efficiency, damageMinimumQuality, damageMinimumQualityChance))
                    {
                        best = seed;
                    }
                }

                if (best == null)
                    return new OptimizationRunResult(scoredCurrent, null, expectedQualityScoringDisabled);

                var slots = new[] { blades, guards, grips, pommels };
                for (int pass = 0; pass < MaximumPartPasses; pass++)
                {
                    bool improved = false;
                    for (int slot = 0; slot < slots.Length; slot++)
                    {
                        foreach (var piece in slots[slot])
                        {
                            var trial = Clone(best);
                            SetPiece(trial, slot, piece);
                            if (!IsValid(trial, limitToInventory, availableMaterials) ||
                                !EvaluateCandidate(trial, craftingLogic, crafter, template, goal, efficiency, damageMinimumQuality, damageMinimumQualityChance) ||
                                trial.Score <= best.Score)
                                continue;

                            best = trial;
                            improved = true;
                        }
                    }

                    if (!improved) break;
                }

                OptimizeSliders(ref best, craftingLogic, crafter, template, goal, efficiency, damageMinimumQuality, damageMinimumQualityChance, limitToInventory, availableMaterials);

                string message = $"Optimized template '{template?.TemplateName?.ToString() ?? "Unknown"}' (Goal: {goal}). Best design: " +
                    $"Blade={best.Blade?.Name?.ToString() ?? "None"}, Guard={best.Guard?.Name?.ToString() ?? "None"}, " +
                    $"Grip={best.Grip?.Name?.ToString() ?? "None"}, Pommel={best.Pommel?.Name?.ToString() ?? "None"}. " +
                    $"Metric: {FormatCandidateMetric(best, goal, efficiency, damageMinimumQuality)}.";
                WriteLog(message);
                return new OptimizationRunResult(scoredCurrent, best, expectedQualityScoringDisabled);
            }
            }
        }

        public static OptimizationRunResult OptimizeOrder(
            Crafting craftingLogic,
            Hero crafter,
            CraftingTemplate template,
            object order,
            bool limitToInventory,
            int minimumCompletionChance)
        {
            minimumCompletionChance = Math.Max(0, Math.Min(100, minimumCompletionChance));
            var behavior = Campaign.Current.GetCampaignBehavior<CraftingCampaignBehavior>();
            if (behavior == null || craftingLogic == null || crafter == null || template == null || order == null)
                return new OptimizationRunResult(null, null, false, true);
            if (!IsOrderEvaluationAvailable())
                return new OptimizationRunResult(null, null, false, true);

            int[] availableMaterials = GetAvailableMaterials(limitToInventory);
            List<CraftingPiece> blades = template.IsPieceTypeUsable(CraftingPiece.PieceTypes.Blade) ? GetOpenedPieces(template, CraftingPiece.PieceTypes.Blade, behavior) : new List<CraftingPiece> { GetInvalidPiece(CraftingPiece.PieceTypes.Blade) };
            List<CraftingPiece> guards = template.IsPieceTypeUsable(CraftingPiece.PieceTypes.Guard) ? GetOpenedPieces(template, CraftingPiece.PieceTypes.Guard, behavior) : new List<CraftingPiece> { GetInvalidPiece(CraftingPiece.PieceTypes.Guard) };
            List<CraftingPiece> grips = template.IsPieceTypeUsable(CraftingPiece.PieceTypes.Handle) ? GetOpenedPieces(template, CraftingPiece.PieceTypes.Handle, behavior) : new List<CraftingPiece> { GetInvalidPiece(CraftingPiece.PieceTypes.Handle) };
            List<CraftingPiece> pommels = template.IsPieceTypeUsable(CraftingPiece.PieceTypes.Pommel) ? GetOpenedPieces(template, CraftingPiece.PieceTypes.Pommel, behavior) : new List<CraftingPiece> { GetInvalidPiece(CraftingPiece.PieceTypes.Pommel) };
            var originalDesign = craftingLogic.CurrentWeaponDesign;
            {
            {
                var current = ReferenceEquals(originalDesign?.Template, template)
                    ? CreateCandidateFromDesign(originalDesign)
                    : null;
                CraftingDesignCandidate? scoredCurrent = null;
                if (current != null && IsCandidateEligible(current, template, behavior) &&
                    IsValid(current, limitToInventory, availableMaterials) &&
                    EvaluateOrderCandidate(current, crafter, template, behavior, order))
                    scoredCurrent = current;

                if (blades.Count == 0 || guards.Count == 0 || grips.Count == 0 || pommels.Count == 0)
                    return new OptimizationRunResult(scoredCurrent, null);

                // Order completion is not monotonic per part: changing one part can
                // lower the chance even when a different pair/triple of parts would
                // be both cheaper and just as reliable. Coordinate descent therefore
                // gets trapped in expensive local optima. Evaluate the complete,
                // unlocked part combinations so the material tie-break is global.
                var best = FindBestOrderCandidate(
                    new[] { blades, guards, grips, pommels },
                    crafter, template, behavior, order,
                    minimumCompletionChance, limitToInventory, availableMaterials);
                if (best == null) return new OptimizationRunResult(scoredCurrent, null);

                OptimizeOrderSliders(ref best, crafter, template, behavior, order, minimumCompletionChance, limitToInventory, availableMaterials);
                WriteLog($"Optimized crafting order for {crafter.Name}: completion chance={best.OrderCompletionChance:P0}, material value={best.MaterialReferenceValue}.");
                return new OptimizationRunResult(scoredCurrent, best);
            }
            }
        }

        private static CraftingDesignCandidate? FindBestOrderCandidate(
            IReadOnlyList<CraftingPiece>[] slots,
            Hero crafter,
            CraftingTemplate template,
            CraftingCampaignBehavior behavior,
            object order,
            int minimumCompletionChance,
            bool limitToInventory,
            int[] availableMaterials)
        {
            CraftingDesignCandidate? best = null;
            var candidate = new CraftingDesignCandidate
            {
                Blade = slots[0][0],
                Guard = slots[1][0],
                Grip = slots[2][0],
                Pommel = slots[3][0]
            };

            Search(0);
            return best;

            void Search(int slot)
            {
                if (slot < slots.Length)
                {
                    foreach (var piece in slots[slot])
                    {
                        SetPiece(candidate, slot, piece);
                        Search(slot + 1);
                    }
                    return;
                }

                if (!IsValid(candidate, limitToInventory, availableMaterials) ||
                    !EvaluateOrderCandidate(candidate, crafter, template, behavior, order))
                    return;

                if (best == null || IsOrderCandidateBetter(candidate, best, minimumCompletionChance))
                    best = Clone(candidate);
            }
        }

        // Orders are evaluated against the game's result method for every possible modifier.
        // The order's requirements are final weapon stats, so a quality label alone is insufficient.
        private static bool EvaluateOrderCandidate(CraftingDesignCandidate candidate, Hero crafter, CraftingTemplate template, CraftingCampaignBehavior behavior, object order)
        {
            var design = CreateDesign(candidate, template);
            candidate.MaterialCosts = NormalizeSmithingCosts(
                Campaign.Current.Models.SmithingModel.GetSmithingCostsForWeaponDesign(design));
            candidate.Difficulty = Campaign.Current.Models.SmithingModel.CalculateWeaponDesignDifficulty(design);
            ItemObject? item = GenerateEvaluationItem(design, crafter);
            if (item == null || !TryGetModifierQualityProbabilities(design, crafter, out var probabilities)) return false;

            candidate.OrderCompletionChance = 0f;
            foreach (var probability in probabilities)
            {
                var modifiers = design.Template.ItemModifierGroup.GetModifiersBasedOnQuality(probability.Item1);
                if (modifiers == null || modifiers.Count == 0)
                {
                    if (IsOrderSuccessful(behavior, order, item, null)) candidate.OrderCompletionChance += probability.Item2;
                    continue;
                }
                float modifierProbability = probability.Item2 / modifiers.Count;
                foreach (var modifier in modifiers)
                {
                    if (IsOrderSuccessful(behavior, order, item, modifier)) candidate.OrderCompletionChance += modifierProbability;
                }
            }
            candidate.MaterialReferenceValue = GetMaterialReferenceValue(candidate.MaterialCosts);
            candidate.Score = -candidate.MaterialReferenceValue;
            return true;
        }

        private static bool IsOrderSuccessful(CraftingCampaignBehavior behavior, object order, ItemObject item, ItemModifier? modifier)
        {
            if (CurrentItemModifierField == null || GetOrderResultMethod == null) return false;
            object? previousModifier = CurrentItemModifierField.GetValue(behavior);
            try
            {
                CurrentItemModifierField.SetValue(behavior, modifier);
                object?[] args = { order, item, false, null, null, 0 };
                GetOrderResultMethod.Invoke(behavior, args);
                return args[2] is bool success && success;
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                CurrentItemModifierField.SetValue(behavior, previousModifier);
            }
        }

        public static bool IsOrderCandidateBetter(CraftingDesignCandidate candidate, CraftingDesignCandidate baseline, int minimumCompletionChance)
        {
            float required = Math.Max(0, Math.Min(100, minimumCompletionChance)) / 100f;
            bool candidateEligible = required == 0f || candidate.OrderCompletionChance >= required;
            bool baselineEligible = required == 0f || baseline.OrderCompletionChance >= required;
            if (candidateEligible != baselineEligible) return candidateEligible;
            if (!candidateEligible && Math.Abs(candidate.OrderCompletionChance - baseline.OrderCompletionChance) > 0.0001f)
                return candidate.OrderCompletionChance > baseline.OrderCompletionChance;
            if (candidate.MaterialReferenceValue != baseline.MaterialReferenceValue)
                return candidate.MaterialReferenceValue < baseline.MaterialReferenceValue;
            return GetTotalMaterialCount(candidate.MaterialCosts) < GetTotalMaterialCount(baseline.MaterialCosts);
        }

        private static void OptimizeOrderSliders(ref CraftingDesignCandidate candidate, Hero crafter, CraftingTemplate template, CraftingCampaignBehavior behavior, object order, int minimumCompletionChance, bool limitToInventory, int[] availableMaterials)
        {
            int[] deltas = { 5, -5, 1, -1 };
            for (int pass = 0; pass < MaximumSliderPasses; pass++)
            {
                bool improved = false;
                for (int slot = 0; slot < 4; slot++)
                {
                    foreach (int delta in deltas)
                    {
                        var trial = Clone(candidate);
                        int previous = GetScale(trial, slot);
                        if (GetPiece(trial, slot).IsEmptyPiece) continue;
                        int next = Math.Max(90, Math.Min(110, previous + delta));
                        if (next == previous) continue;
                        SetScale(trial, slot, next);
                        if (!IsValid(trial, limitToInventory, availableMaterials) ||
                            !EvaluateOrderCandidate(trial, crafter, template, behavior, order) ||
                            !IsOrderCandidateBetter(trial, candidate, minimumCompletionChance))
                            continue;
                        candidate = trial;
                        improved = true;
                    }
                }
                if (!improved) break;
            }
        }

        private static int[] GetAvailableMaterials(bool limitToInventory)
        {
            int[] availableMaterials = new int[9];
            if (!limitToInventory) return availableMaterials;
            var roster = MobileParty.MainParty.ItemRoster;
            var smithingModel = Campaign.Current.Models.SmithingModel;
            var lockKeys = InventoryLockHelper.GetCurrentLockKeys();
            for (int i = 0; i < 9; i++)
            {
                var material = smithingModel.GetCraftingMaterialItem((CraftingMaterials)i);
                availableMaterials[i] = material == null ? 0 : GetUnlockedItemCount(roster, material, lockKeys);
            }
            return availableMaterials;
        }

        private static int GetUnlockedItemCount(ItemRoster roster, ItemObject item, IReadOnlyCollection<string> lockKeys)
        {
            int count = 0;
            for (int index = 0; index < roster.Count; index++)
            {
                var entry = roster.GetElementCopyAtIndex(index);
                if (entry.EquipmentElement.Item != item ||
                    InventoryLockHelper.IsLocked(entry.EquipmentElement, lockKeys))
                    continue;
                count += entry.Amount;
            }
            return count;
        }

        private static int GetTotalMaterialCount(int[] costs)
        {
            int total = 0;
            foreach (int cost in costs) total += cost;
            return total;
        }

        private static List<CraftingPiece> GetOpenedPieces(CraftingTemplate template, CraftingPiece.PieceTypes type, CraftingCampaignBehavior behavior)
        {
            var pieces = new List<CraftingPiece>();
            foreach (var piece in template.Pieces)
            {
                if (piece.PieceType == type && behavior.IsOpened(piece, template)) pieces.Add(piece);
            }
            return pieces;
        }

        // The current UI design can be stale after switching weapon classes. Never let it seed
        // a search unless every slot is valid for the template and unlocked for this campaign.
        internal static bool IsCandidateEligible(CraftingDesignCandidate candidate, CraftingTemplate template, CraftingCampaignBehavior behavior)
        {
            if (candidate == null || template == null || behavior == null) return false;
            return IsEligiblePiece(candidate.Blade, CraftingPiece.PieceTypes.Blade, template, behavior) &&
                   IsEligiblePiece(candidate.Guard, CraftingPiece.PieceTypes.Guard, template, behavior) &&
                   IsEligiblePiece(candidate.Grip, CraftingPiece.PieceTypes.Handle, template, behavior) &&
                   IsEligiblePiece(candidate.Pommel, CraftingPiece.PieceTypes.Pommel, template, behavior);
        }

        private static bool IsEligiblePiece(CraftingPiece piece, CraftingPiece.PieceTypes expectedType, CraftingTemplate template, CraftingCampaignBehavior behavior)
        {
            if (piece == null) return false;
            if (piece.IsEmptyPiece) return ReferenceEquals(piece, GetInvalidPiece(expectedType));
            if (piece.PieceType != expectedType || !behavior.IsOpened(piece, template)) return false;
            foreach (var templatePiece in template.Pieces)
                if (ReferenceEquals(templatePiece, piece)) return true;
            return false;
        }

        private static void AccumulateCosts(CraftingPiece piece, int[] costs)
        {
            if (piece == null || piece.IsEmptyPiece) return;
            foreach (var cost in piece.MaterialsUsed)
            {
                int index = (int)cost.Item1;
                if (index >= 0 && index < 9)
                {
                    costs[index] += cost.Item2;
                }
            }
        }

        private static bool CanAfford(int[] costs, int[] available)
        {
            for (int i = 0; i < 9; i++)
            {
                if (costs[i] > available[i]) return false;
            }
            return true;
        }

        private static bool EvaluateCandidate(
            CraftingDesignCandidate candidate,
            Crafting craftingLogic,
            Hero crafter,
            CraftingTemplate template,
            OptimizationGoal goal,
            OptimizationEfficiency efficiency,
            MinimumCraftQuality damageMinimumQuality,
            int damageMinimumQualityChance)
        {
            candidate.Template = template;
            var design = CreateDesign(candidate, template);
            candidate.MaterialCosts = NormalizeSmithingCosts(
                Campaign.Current.Models.SmithingModel.GetSmithingCostsForWeaponDesign(design));
            candidate.Difficulty = Campaign.Current.Models.SmithingModel.CalculateWeaponDesignDifficulty(design);

            ItemObject? item = GenerateEvaluationItem(design, crafter);

            if (item == null)
            {
                return false;
            }

            candidate.QualityChance = 1f;
            if (goal == OptimizationGoal.Damage)
            {
                if (!TryGetModifierQualityProbabilities(design, crafter, out var probabilities)) return false;
                candidate.QualityChance = 0f;
                foreach (var probability in probabilities)
                {
                    if ((int)probability.Item1 >= (int)damageMinimumQuality)
                        candidate.QualityChance += probability.Item2;
                }
                if (damageMinimumQualityChance > 0 && candidate.QualityChance < damageMinimumQualityChance / 100f) return false;
            }

            int value = item.Value;
            candidate.UsesExpectedQualityScore = false;
            if (goal == OptimizationGoal.SellValue && TryGetExpectedValue(design, crafter, item, out int expectedValue))
            {
                value = expectedValue;
                candidate.UsesExpectedQualityScore = true;
            }
            int maxDmg = 0;
            if (item.WeaponComponent != null && item.WeaponComponent.PrimaryWeapon != null)
            {
                var w = item.WeaponComponent.PrimaryWeapon;
                maxDmg = Math.Max(w.SwingDamage, w.ThrustDamage);
            }

            candidate.Value = value;
            // Vanilla awards free-build XP from this base ItemObject before the quality modifier is attached.
            // Its expected value across all quality outcomes is therefore this same exact game-model result.
            candidate.SmithingXp = Campaign.Current.Models.SmithingModel.GetSkillXpForSmithingInFreeBuildMode(item);
            candidate.MaxDamage = maxDmg;
            candidate.StaminaCost = Campaign.Current.Models.SmithingModel.GetEnergyCostForSmithing(item, crafter);
            candidate.MaterialReferenceValue = GetMaterialReferenceValue(candidate.MaterialCosts);

            float rawScore;
            switch (goal)
            {
                case OptimizationGoal.Damage:
                    rawScore = maxDmg;
                    break;
                case OptimizationGoal.SmithingXp:
                    rawScore = candidate.SmithingXp;
                    break;
                default:
                    rawScore = value;
                    break;
            }
            candidate.Score = goal == OptimizationGoal.Damage
                ? rawScore
                : ApplyEfficiency(rawScore, candidate, efficiency);
            return true;
        }

        // Candidate evaluation must not call the campaign crafting APIs: those perform the real
        // craft and can award XP. This game load helper constructs a complete transient item only.
        private static ItemObject? GenerateEvaluationItem(WeaponDesign design, Hero crafter)
        {
            if (InitializePreCraftedWeaponMethod == null) return null;
            try
            {
                return InitializePreCraftedWeaponMethod.Invoke(null, new object[]
                {
                    new ItemObject("smithing_optimizer_evaluation"), design,
                    new TextObject("Smithing Optimizer Evaluation"), crafter.Culture
                }) as ItemObject;
            }
            catch (Exception ex)
            {
                WriteLog($"Unable to create an evaluation-only candidate item: {ex.GetBaseException().Message}");
                return null;
            }
        }

        private static CraftingPiece GetInvalidPiece(CraftingPiece.PieceTypes type) =>
            WeaponDesignElement.GetInvalidPieceForType(type).CraftingPiece;

        private static WeaponDesignElement CreatePieceElement(CraftingPiece piece, int scale, CraftingPiece.PieceTypes type)
        {
            if (piece == null || piece.IsEmptyPiece)
            {
                return WeaponDesignElement.GetInvalidPieceForType(type);
            }
            return WeaponDesignElement.CreateUsablePiece(piece, scale);
        }

        private static void OptimizeSliders(ref CraftingDesignCandidate candidate, Crafting craftingLogic, Hero crafter, CraftingTemplate template, OptimizationGoal goal, OptimizationEfficiency efficiency, MinimumCraftQuality damageMinimumQuality, int damageMinimumQualityChance, bool limitToInventory, int[] availableMaterials)
        {
            int[] deltas = { 5, -5, 1, -1 };
            for (int pass = 0; pass < MaximumSliderPasses; pass++)
            {
                bool improved = false;
                for (int slot = 0; slot < 4; slot++)
                {
                    foreach (int delta in deltas)
                    {
                        var trial = Clone(candidate);
                        int previous = GetScale(trial, slot);
                        if (GetPiece(trial, slot).IsEmptyPiece) continue;
                        int next = Math.Max(90, Math.Min(110, previous + delta));
                        if (next == previous) continue;
                        SetScale(trial, slot, next);
                        if (!IsValid(trial, limitToInventory, availableMaterials) ||
                            !EvaluateCandidate(trial, craftingLogic, crafter, template, goal, efficiency, damageMinimumQuality, damageMinimumQualityChance) ||
                            trial.Score <= candidate.Score)
                            continue;

                        candidate = trial;
                        improved = true;
                    }
                }
                if (!improved) break;
            }
        }

        private static CraftingDesignCandidate CreateLowestCostSeed(List<CraftingPiece> blades, List<CraftingPiece> guards, List<CraftingPiece> grips, List<CraftingPiece> pommels)
        {
            return new CraftingDesignCandidate
            {
                Blade = GetLowestCostPiece(blades),
                Guard = GetLowestCostPiece(guards),
                Grip = GetLowestCostPiece(grips),
                Pommel = GetLowestCostPiece(pommels)
            };
        }

        private static CraftingPiece GetLowestCostPiece(List<CraftingPiece> pieces)
        {
            CraftingPiece best = pieces[0];
            int bestCost = GetPieceMaterialCost(best);
            for (int i = 1; i < pieces.Count; i++)
            {
                int cost = GetPieceMaterialCost(pieces[i]);
                if (cost < bestCost) { best = pieces[i]; bestCost = cost; }
            }
            return best;
        }

        private static int GetPieceMaterialCost(CraftingPiece piece)
        {
            if (piece == null || piece.IsEmptyPiece) return 0;
            int cost = 0;
            foreach (var material in piece.MaterialsUsed) cost += material.Item2;
            return cost;
        }

        private static CraftingDesignCandidate? CreateCandidateFromDesign(WeaponDesign design)
        {
            if (design == null || design.UsedPieces == null || design.UsedPieces.Length < 4) return null;
            return new CraftingDesignCandidate
            {
                Blade = design.UsedPieces[0]?.CraftingPiece ?? GetInvalidPiece(CraftingPiece.PieceTypes.Blade),
                Guard = design.UsedPieces[1]?.CraftingPiece ?? GetInvalidPiece(CraftingPiece.PieceTypes.Guard),
                Grip = design.UsedPieces[2]?.CraftingPiece ?? GetInvalidPiece(CraftingPiece.PieceTypes.Handle),
                Pommel = design.UsedPieces[3]?.CraftingPiece ?? GetInvalidPiece(CraftingPiece.PieceTypes.Pommel),
                BladeScale = design.UsedPieces[0]?.ScalePercentage ?? 100,
                GuardScale = design.UsedPieces[1]?.ScalePercentage ?? 100,
                GripScale = design.UsedPieces[2]?.ScalePercentage ?? 100,
                PommelScale = design.UsedPieces[3]?.ScalePercentage ?? 100
            };
        }

        private static CraftingDesignCandidate Clone(CraftingDesignCandidate source)
        {
            return new CraftingDesignCandidate
            {
                Blade = source.Blade, Guard = source.Guard, Grip = source.Grip, Pommel = source.Pommel,
                Template = source.Template,
                BladeScale = source.BladeScale, GuardScale = source.GuardScale,
                GripScale = source.GripScale, PommelScale = source.PommelScale,
                Score = source.Score, Value = source.Value, SmithingXp = source.SmithingXp,
                MaxDamage = source.MaxDamage, Difficulty = source.Difficulty,
                StaminaCost = source.StaminaCost, MaterialReferenceValue = source.MaterialReferenceValue,
                QualityChance = source.QualityChance,
                OrderCompletionChance = source.OrderCompletionChance,
                UsesExpectedQualityScore = source.UsesExpectedQualityScore,
                MaterialCosts = (int[])source.MaterialCosts.Clone()
            };
        }

        private static bool IsExpectedQualityScoringAvailable()
        {
            return ModifierQualityProbabilitiesMethod != null && EquipmentElementItemValueProperty != null &&
                   typeof(DefaultSmithingModel).Assembly.ManifestModule.ModuleVersionId == SupportedCampaignSystemMvid;
        }

        private static bool IsOrderEvaluationAvailable()
        {
            return CurrentItemModifierField != null && GetOrderResultMethod != null &&
                   typeof(DefaultSmithingModel).Assembly.ManifestModule.ModuleVersionId == SupportedCampaignSystemMvid &&
                   ExpectedQualityScoringAvailable;
        }

        private static bool TryGetExpectedValue(WeaponDesign design, Hero crafter, ItemObject item, out int expectedValue)
        {
            expectedValue = item.Value;
            try
            {
                if (!TryGetModifierQualityProbabilities(design, crafter, out var probabilities)) return false;

                float total = 0f;
                foreach (var probability in probabilities)
                {
                    var modifiers = design.Template.ItemModifierGroup.GetModifiersBasedOnQuality(probability.Item1);
                    if (modifiers == null || modifiers.Count == 0)
                    {
                        total += probability.Item2 * item.Value;
                        continue;
                    }

                    float qualityValue = 0f;
                    foreach (var modifier in modifiers)
                    {
                        var equipment = new EquipmentElement(item, modifier, null, false);
                        qualityValue += (int)EquipmentElementItemValueProperty!.GetValue(equipment)!;
                    }
                    total += probability.Item2 * (qualityValue / modifiers.Count);
                }

                expectedValue = (int)Math.Round(total, MidpointRounding.AwayFromZero);
                return true;
            }
            catch (Exception)
            {
                if (!_expectedQualityCompatibilityLogged)
                {
                    _expectedQualityCompatibilityLogged = true;
                    WriteLog("Expected-quality scoring is disabled because the game's quality data could not be read safely. Sell Value uses the base crafted-item value until Smithing Optimizer is updated.");
                }
                return false;
            }
        }

        private static bool TryGetModifierQualityProbabilities(WeaponDesign design, Hero crafter, out List<ValueTuple<ItemQuality, float>> probabilities)
        {
            probabilities = null!;
            if (!ExpectedQualityScoringAvailable)
            {
                LogQualityCompatibilityFailure("the supported TaleWorlds.CampaignSystem assembly changed");
                return false;
            }

            try
            {
                probabilities = ModifierQualityProbabilitiesMethod!.Invoke(Campaign.Current.Models.SmithingModel, new object[] { design, crafter })
                    as List<ValueTuple<ItemQuality, float>> ?? null!;
                if (probabilities != null && probabilities.Count > 0) return true;
            }
            catch (Exception)
            {
                // The common fallback below logs once and leaves the candidate unscored.
            }

            LogQualityCompatibilityFailure("the game's quality data could not be read safely");
            return false;
        }

        private static void LogQualityCompatibilityFailure(string reason)
        {
            if (_expectedQualityCompatibilityLogged) return;
            _expectedQualityCompatibilityLogged = true;
            WriteLog($"Expected-quality scoring and damage quality gating are disabled because {reason}. Sell Value uses base item value until Smithing Optimizer is updated.");
        }

        private static int GetMaterialReferenceValue(int[] materialCosts)
        {
            int total = 0;
            var smithingModel = Campaign.Current.Models.SmithingModel;
            for (int i = 0; i < materialCosts.Length; i++)
            {
                if (materialCosts[i] <= 0) continue;
                var material = smithingModel.GetCraftingMaterialItem((CraftingMaterials)i);
                total += materialCosts[i] * (material?.Value ?? 0);
            }
            return total;
        }

        private static int[] NormalizeSmithingCosts(int[] modelCosts)
        {
            // DefaultSmithingModel reports forge consumption as negative deltas
            // (including the charcoal slot). The optimizer stores requirements as
            // positive quantities so affordability and material-value comparisons
            // use the same representation.
            var costs = new int[modelCosts.Length];
            for (int i = 0; i < modelCosts.Length; i++)
                costs[i] = Math.Max(0, -modelCosts[i]);
            return costs;
        }

        private static float ApplyEfficiency(float rawScore, CraftingDesignCandidate candidate, OptimizationEfficiency efficiency)
        {
            return efficiency switch
            {
                OptimizationEfficiency.PerStamina => rawScore / Math.Max(1, candidate.StaminaCost),
                OptimizationEfficiency.PerMaterialValue => rawScore / Math.Max(1, candidate.MaterialReferenceValue),
                _ => rawScore
            };
        }

        internal static string FormatCandidateMetric(CraftingDesignCandidate candidate, OptimizationGoal goal, OptimizationEfficiency efficiency, MinimumCraftQuality damageMinimumQuality)
        {
            if (goal == OptimizationGoal.Damage)
                return $"Damage={candidate.MaxDamage}; {damageMinimumQuality}+Chance={candidate.QualityChance:P0}";

            string label = goal == OptimizationGoal.SmithingXp ? "XP" : "Value";
            string unit = goal == OptimizationGoal.SmithingXp ? string.Empty : "d";
            int rawValue = goal == OptimizationGoal.SmithingXp ? candidate.SmithingXp : candidate.Value;
            return efficiency switch
            {
                OptimizationEfficiency.PerStamina => $"{label}/stamina={candidate.Score:F2}",
                OptimizationEfficiency.PerMaterialValue => $"{label}/material-value={candidate.Score:F2}",
                _ => $"{label}={rawValue}{unit}"
            };
        }

        private static WeaponDesign CreateDesign(CraftingDesignCandidate candidate, CraftingTemplate template)
        {
            return new WeaponDesign(template, new TextObject("Optimized Weapon"), new[]
            {
                CreatePieceElement(candidate.Blade, candidate.BladeScale, CraftingPiece.PieceTypes.Blade),
                CreatePieceElement(candidate.Guard, candidate.GuardScale, CraftingPiece.PieceTypes.Guard),
                CreatePieceElement(candidate.Grip, candidate.GripScale, CraftingPiece.PieceTypes.Handle),
                CreatePieceElement(candidate.Pommel, candidate.PommelScale, CraftingPiece.PieceTypes.Pommel)
            }, "optimizer");
        }

        private static bool IsValid(CraftingDesignCandidate candidate, bool limitToInventory, int[] availableMaterials)
        {
            int[] costs = new int[9];
            AccumulateCosts(candidate.Blade, costs);
            AccumulateCosts(candidate.Guard, costs);
            AccumulateCosts(candidate.Grip, costs);
            AccumulateCosts(candidate.Pommel, costs);
            // The game model charges one charcoal for every forge operation in
            // addition to the materials declared by the selected pieces.
            costs[(int)CraftingMaterials.Charcoal]++;
            candidate.MaterialCosts = costs;
            return !limitToInventory || CanAfford(costs, availableMaterials);
        }

        private static CraftingPiece GetPiece(CraftingDesignCandidate candidate, int slot) => slot switch
        {
            0 => candidate.Blade, 1 => candidate.Guard, 2 => candidate.Grip, _ => candidate.Pommel
        };

        private static void SetPiece(CraftingDesignCandidate candidate, int slot, CraftingPiece piece)
        {
            switch (slot) { case 0: candidate.Blade = piece; break; case 1: candidate.Guard = piece; break; case 2: candidate.Grip = piece; break; default: candidate.Pommel = piece; break; }
        }

        private static int GetScale(CraftingDesignCandidate candidate, int slot) => slot switch
        {
            0 => candidate.BladeScale, 1 => candidate.GuardScale, 2 => candidate.GripScale, _ => candidate.PommelScale
        };

        private static void SetScale(CraftingDesignCandidate candidate, int slot, int scale)
        {
            switch (slot) { case 0: candidate.BladeScale = scale; break; case 1: candidate.GuardScale = scale; break; case 2: candidate.GripScale = scale; break; default: candidate.PommelScale = scale; break; }
        }

        internal static void WriteLog(string message)
        {
            try
            {
                string path = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "Mount and Blade II Bannerlord",
                    "Configs",
                    "SmithingOptimizer_Log.txt"
                );
                string dir = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !System.IO.Directory.Exists(dir))
                {
                    System.IO.Directory.CreateDirectory(dir);
                }
                System.IO.File.AppendAllText(path, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + message + "\n");
            }
            catch {}
        }
    }
}
