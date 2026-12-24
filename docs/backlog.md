# Development backlog

These are proposals and investigation notes. Reproduce reported behavior on a copied save before changing the implementation.

## Fix contradicting cross-category smelt training prompts

- *Observed behavior:* Opening the forge on a low-scoring weapon category while another unlocked category scores much higher can display a weapon-category recommendation alongside a "better training" smelt prompt whose XP efficiency is actually lower than the recommended craftable category.
- *Suspected cause:* `CraftingPatches.RunOptimization` evaluates cross-template alternatives in `PresentBetterTemplateAlternative` without switching categories, then passes the un-switched active template's candidate score into `MaybeRecommendTrainingAlternative`.
- *Suggested fix:* Compare training alternatives against the highest-scoring eligible craft across all unlocked templates (or switch to that template automatically when cross-category auto-switching is enabled) and suppress smelt training prompts whenever an available craft beats the smelt candidate.

## Stabilize part and slider search against local optima

- **Slider-dependent score oscillation on the same unlocked parts:**
  - *Observed behavior:* Re-running optimization or adjusting sliders manually on an unchanged set of unlocked parts can jump between noticeably different efficiency plateaus and oscillate back and forth.
  - *Suspected cause:* `OptimizerEngine.Optimize` seeds coordinate descent from `Clone(scoredCurrent)` when the active UI design is valid—inheriting current UI pieces and slider scales—and otherwise starts from a lowest-cost seed at default scales. It optimizes parts for up to three passes with sliders held fixed, then runs `OptimizeSliders` with local step deltas (`±5`, `±1`) requiring strict score improvement (`trial.Score > candidate.Score`). Because vanilla free-build XP and stamina costs truncate to integers, small slider steps can sit on flat integer plateaus (`0` delta) while larger slider shifts cross a damage, value, or stamina threshold that changes which part combination is optimal.
  - *Suggested fix:* Make candidate search deterministic and independent of the current UI state (retaining `scoredCurrent` only as a final non-regression check). Evaluate full unlocked part combinations when the search space is small (matching `FindBestOrderCandidate`), or run multi-start / beam search across top primary parts using boundary and midpoint slider presets (`90`, `100`, `110`) before fine slider refinement that can step across flat integer plateaus. Also update material counting in `OptimizerEngine.Optimize` to exclude locked material stacks via `InventoryLockHelper`, matching `OptimizeOrder`.

## Add crafting order optimization goal (minimize cost vs maximize XP)

- *Observed behavior:* Crafting order optimization always selects the cheapest material combination that satisfies the completion-chance gate, leaving substantial Smithing XP on the table when fulfilling orders during skill progression.
- *Suspected cause:* Vanilla `DefaultSmithingModel.GetSkillXpForSmithingInCraftingOrderMode` awards five times the base XP of free-build mode (`0.10 * item.Value` versus `0.02 * item.Value`) before `CraftingOrder.GetOrderExperience` applies stat and tier factors, whereas `OptimizerEngine.EvaluateOrderCandidate` and `IsOrderCandidateBetter` rank eligible candidates strictly by lowest `MaterialReferenceValue` and total material count.
- *Suggested fix:* Add a crafting order objective setting (`Minimize Material Cost` versus `Maximize Order XP`) that still respects `OrderMinimumCompletionChance` and the selected efficiency basis (`Raw`, `Per Stamina`, or `Per Material Value`), evaluating expected order XP across modifier quality probabilities when maximizing XP.

## Fix candidate evaluation failure on certain weapon templates

- *Observed behavior:* Cross-template optimization repeatedly logs `Unable to create an evaluation-only candidate item: Object reference not set to an instance of an object` on specific templates (observed on two-handed polearms), causing those templates to be skipped during cross-category recommendations.
- *Suspected cause:* `OptimizerEngine.GenerateEvaluationItem` invokes `Crafting.InitializePreCraftedWeaponOnLoad`, which likely dereferences a null member on an unused piece slot sentinel, piece scale, or template metadata combination.
- *Suggested fix:* Reproduce across every vanilla `CraftingTemplate`, trace the null dereference inside `InitializePreCraftedWeaponOnLoad`, normalize the candidate `WeaponDesign` inputs so transient evaluation items construct cleanly for all templates, and add regression coverage.

## Auto-upgrade active designs and auto-select worst-modifier smelt stacks

- **Automatic design and category progression:**
  - *Observed behavior:* Unlocking new parts only re-optimizes within the currently active `CraftingTemplate`, leaving higher-scoring weapon categories unselected and requiring manual checks after unlocking parts during smelting.
  - *Suspected cause:* `OnNewPieceUnlockedPostfix` optimizes only `context.Template`, `PresentBetterTemplateAlternative` is advisory-only, and unlocks triggered in the Smelt tab do not switch or refresh the active free-build category on return.
  - *Suggested fix:* Add an opt-in setting to automatically switch to the highest-scoring weapon category and design when entering free-build mode or unlocking parts, refreshing cleanly when switching back from Smelt to Forge.

- **Smelt-tab auto-selection with worst-modifier priority:**
  - *Observed behavior:* Vanilla `SmeltingVM` splits each modifier variant into a separate row without displaying the modifier name, and refreshing or depleting a stack can jump selection back to the first row, risking accidental smelting of superior-modifier copies.
  - *Suspected cause:* Vanilla `DefaultSmithingModel` calculates smelting XP, stamina cost, metal yield, and part research solely from `ItemObject`, ignoring `ItemModifier` (which affects market sell value and combat stats only), while `SmeltingVM` binds separate `SmeltingItemVM` entries per `EquipmentElement` and resets selection index on list refresh.
  - *Suggested fix:* Add `SmeltingVM` optimization (manual action and/or opt-in auto-selection on entering Smelt and after each smelt) that ranks unlocked smeltable stacks by the active training/material goal and breaks ties by lowest `EquipmentElement.ItemValue` / worst `ItemModifier` first, preserving base and positive-modifier copies for equipping or sale and keeping selection pinned deterministically across stack refreshes.

## Coordinate smelt retention, donor purchases, and craft preferences with Equipment Manager

Keep `SmithingOptimizer` and `EquipmentManager` decoupled at the assembly level and coordinate through [Bannerlord Automation Core](https://github.com/JohnnyBraver/Bannerlord-Automation-Core):

- **Worst-modifier-first smelt reservations (`IAutomationReservationProvider`):**
  - *Observed behavior:* Looted and crafted weapons intended for smelting must be locked manually to prevent automatic pre-sale during settlement entry.
  - *Suspected cause:* `EquipmentManager` equips upgrades during Core's Preparation phase and submits unprotected spare weapons for Pre-Sell, while `SmithingOptimizer` does not yet register inventory reservations.
  - *Suggested fix:* Register an `IAutomationReservationProvider` in `SmithingOptimizer` (paired with Core pre-sale reservation enforcement) to reserve optimal smelt candidates—for XP efficiency, part research, or metal deficits—after Preparation auto-equip and before Pre-Sell, prioritizing worst-modifier `EquipmentElement` stacks first so higher-value modifiers remain eligible for equipping or sale.

- **Market metal-donor and training-smelt purchases (`IAutomationRequestProvider`):**
  - *Observed behavior:* Cheap market weapons that smelt into scarce metals or high training XP more efficiently than refining must be bought and protected manually.
  - *Suspected cause:* `SmithingOptimizerProvider` currently requests only hardwood and does not inspect `context.MerchantInventory.Weapons`.
  - *Suggested fix:* Extend `SmithingOptimizerProvider` to submit `ForMarketItems` requests for cost-effective metal-donor and smelt-training weapons within `SupplyRequestProfile` and `SupplyGoldReserve` (naturally favoring cheap negative-modifier listings since smelting yield ignores modifiers), paired with reservations so subsequent trade phases do not resell them.

- **Equipment-preference-driven crafting targets:**
  - *Observed behavior:* Optimizing crafts for raw max swing/thrust damage does not account for hero loadout roles, handedness, reach, handling, or projectile preferences, so custom crafts may not qualify as automatic equipment upgrades.
  - *Suspected cause:* `SmithingOptimizer` has no visibility into `EquipmentManager` slot demand or weapon comparison weights.
  - *Suggested fix:* Consume an optional read-only candidate-scoring callback in `SettlementAutomationCore` (passing the transient candidate `ItemObject` already produced during optimization) so `SmithingOptimizer` can target crafts that maximize real party upgrade value without referencing `EquipmentManager` directly.

## Extract shared read-only game mechanics into Bannerlord Data Library

- *Observed behavior:* Multiple modules independently inspect or reflect over `ItemObject`, `EquipmentElement` modifiers, transient crafted-item evaluation, quality probability distributions, and model XP/cost formulas.
- *Suspected cause:* Read-only item modifier math and smithing/campaign mechanics observations currently live inside individual feature repositories instead of a shared observation library.
- *Suggested fix:* Move reusable, side-effect-free game observations—such as modifier-adjusted `EquipmentElement` weapon stats and item values, smelting/free-build/order XP and cost queries, and version-guarded quality probability inspection—into [Bannerlord Data Library](https://github.com/JohnnyBraver/Bannerlord-Data-Library), leaving UI patches and optimization policy in `SmithingOptimizer` and transaction orchestration in `SettlementAutomationCore`.
