using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

using ACE.Common;
using ACE.Common.Extensions;
using ACE.Common.Logging;
using ACE.Database;
using ACE.Database.Models.World;
using ACE.DatLoader;
using ACE.DatLoader.FileTypes;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;
using ACE.Server.Entity.Mutations;
using ACE.Server.Factories;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.WorldObjects;

using Microsoft.EntityFrameworkCore.ChangeTracking;
using Weenie = ACE.Entity.Models.Weenie;
using Microsoft.Extensions.Logging;

namespace ACE.Server.Managers
{
    public partial class RecipeManager
    {
        private static readonly ILogger log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public static Recipe GetRecipe(Player player, WorldObject source, WorldObject target)
        {
            // PY16 recipes
            var cookbook = DatabaseManager.World.GetCachedCookbook(source.WeenieClassId, target.WeenieClassId);
            if (cookbook != null)
                return cookbook.Recipe;

            // if none exists, try finding new recipe
            return GetNewRecipe(player, source, target);
        }

        public static void UseObjectOnTarget(Player player, WorldObject source, WorldObject target, bool confirmed = false)
        {
            if (player.IsBusy)
            {
                player.SendUseDoneEvent(WeenieError.YoureTooBusy);
                return;
            }

            var allowCraftInCombat = PropertyManager.GetBool("allow_combat_mode_crafting").Item;

            if (!allowCraftInCombat && player.CombatMode != CombatMode.NonCombat)
            {
                player.SendUseDoneEvent(WeenieError.YouMustBeInPeaceModeToTrade);
                return;
            }

            if (source == target)
            {
                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"The {source.NameWithMaterial} cannot be combined with itself.", ChatMessageType.Craft));
                player.Session.Network.EnqueueSend(new GameEventCommunicationTransientString(player.Session, $"You can't use the {source.NameWithMaterial} on itself."));
                player.SendUseDoneEvent();
                return;
            }

            if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM && source.ItemType == ItemType.TinkeringMaterial && target.ItemType == ItemType.TinkeringMaterial)
            {
                AttemptCombineSalvageBags(player, source, target, confirmed);
                return;
            }

            var recipe = GetRecipe(player, source, target);

            if (recipe == null)
            {
                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"The {source.NameWithMaterial} cannot be used on the {target.NameWithMaterial}.", ChatMessageType.Craft));
                player.SendUseDoneEvent();
                return;
            }

            // verify requirements
            if (!VerifyRequirements(recipe, player, source, target))
            {
                player.SendUseDoneEvent(WeenieError.YouDoNotPassCraftingRequirements);
                return;
            }

            if (recipe.IsTinkering())
                log.LogInformation("[TINKERING] {Name}.UseObjectOnTarget({SourceNameWithMaterial}, {TargetNameWithMaterial}) | Status: {ConfirmedPrefix}confirmed", player.Name, source.NameWithMaterial, target.NameWithMaterial, (confirmed ? "" : "un"));

            var percentSuccess = GetRecipeChance(player, source, target, recipe);

            var wieldError = false;
            var activateError = false;
            if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM && recipe.SuccessWCID != 0)
            {
                var testItem = WorldObjectFactory.CreateNewWorldObject(recipe.SuccessWCID);
                if (testItem != null)
                {
                    if (testItem.ValidLocations != EquipMask.None)
                    {
                        wieldError = player.CheckWieldRequirements(testItem) != WeenieError.None;
                        activateError = !testItem.CheckUseRequirements(player, true).Success;
                    }
                    else if(testItem.ItemUseable.HasValue && testItem.ItemUseable != Usable.Undef && testItem.ItemUseable != Usable.No)
                        activateError = !testItem.CheckUseRequirements(player, true).Success;

                    testItem.Destroy();
                }
            }

            if (percentSuccess == null)
            {
                player.SendUseDoneEvent();
                return;
            }

            var hasDifficulty = HasDifficulty(recipe);
            var showDialog = (wieldError || activateError || hasDifficulty) && player.GetCharacterOption(CharacterOption.UseCraftingChanceOfSuccessDialog);

            if (!confirmed && player.LumAugSkilledCraft > 0)
                player.SendMessage($"Your Aura of the Craftman augmentation increased your skill by {player.LumAugSkilledCraft}!");

            var motionCommand = MotionCommand.ClapHands;

            var actionChain = new ActionChain();
            var nextUseTime = 0.0f;

            player.IsBusy = true;

            if (allowCraftInCombat && player.CombatMode != CombatMode.NonCombat)
            {
                // Drop out of combat mode.  This depends on the server property "allow_combat_mode_craft" being True.
                // If not, this action would have aborted due to not being in NonCombat mode.
                var stanceTime = player.SetCombatMode(CombatMode.NonCombat);
                actionChain.AddDelaySeconds(stanceTime);

                nextUseTime += stanceTime;
            }

            var motion = new Motion(player, motionCommand);
            var currentStance = player.CurrentMotionState.Stance; // expected to be MotionStance.NonCombat
            var clapTime = !confirmed ? Physics.Animation.MotionTable.GetAnimationLength(player.MotionTableId, currentStance, motionCommand) : 0.0f;

            if (!confirmed)
            {
                actionChain.AddAction(player, () => player.SendMotionAsCommands(motionCommand, currentStance));
                actionChain.AddDelaySeconds(clapTime);

                nextUseTime += clapTime;
            }

            if (showDialog && !confirmed)
            {
                if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM && recipe.IsTinkering())
                    actionChain.AddAction(player, () => ShowDialog(player, source, target, null, hasDifficulty ? percentSuccess.Value : null, wieldError, activateError));
                else
                    actionChain.AddAction(player, () => ShowDialog(player, source, target, recipe, hasDifficulty ? percentSuccess.Value : null, wieldError, activateError));
                actionChain.AddAction(player, () => player.IsBusy = false);
                
                log.LogInformation($"Player = {player.Name}; Tool = {source.Name}; Target = {target.Name}; Chance on confirmation dialog: {percentSuccess.Value}");
            }
            else
            {
                actionChain.AddAction(player, () => HandleRecipe(player, source, target, recipe, percentSuccess.Value));

                actionChain.AddAction(player, () =>
                {
                    if (!showDialog)
                        player.SendUseDoneEvent();

                    player.IsBusy = false;
                });
                
                log.LogInformation($"Player = {player.Name}; Tool = {source.Name}; Target = {target.Name}; Chance after confirmation dialog: {percentSuccess.Value}");
            }

            actionChain.EnqueueChain();

            player.NextUseTime = DateTime.UtcNow.AddSeconds(nextUseTime);
        }

        public static bool HasDifficulty(Recipe recipe)
        {
            if (recipe.IsTinkering())
                return true;

            return recipe.Skill > 0 && recipe.Difficulty > 0;
        }

        public static double? GetRecipeChance(Player player, WorldObject source, WorldObject target, Recipe recipe)
        {
            if (recipe.IsTinkering())
                return GetTinkerChance(player, source, target, recipe);

            if (!HasDifficulty(recipe))
                return 1.0;

            var playerSkill = player.GetCreatureSkill((Skill)recipe.Skill);

            if (playerSkill == null)
            {
                // this shouldn't happen, but sanity check for unexpected nulls
                log.LogWarning("RecipeManager.GetRecipeChance({PlayerName}, {SourceName}, {TargetName}): recipe {Id} missing skill", player.Name, source.Name, target.Name, recipe.Id);
                return null;
            }

            // check for pre-MoA skill
            // convert into appropriate post-MoA skill
            // pre-MoA melee weapons: get highest melee weapons skill
            var newSkill = player.ConvertToMoASkill(playerSkill.Skill);

            playerSkill = player.GetCreatureSkill(newSkill);

            //Console.WriteLine("Required skill: " + skill.Skill);

            if (playerSkill.AdvancementClass < SkillAdvancementClass.Trained)
            {
                player.SendWeenieError(WeenieError.YouAreNotTrainedInThatTradeSkill);
                return null;
            }

            //Console.WriteLine("Skill difficulty: " + recipe.Recipe.Difficulty);

            var playerCurrentPlusLumAugSkilledCraft = playerSkill.Current + (uint)player.LumAugSkilledCraft;

            var successChance = SkillCheck.GetSkillChance(playerCurrentPlusLumAugSkilledCraft, recipe.Difficulty);

            return successChance;
        }

        public static double? GetTinkerChance(Player player, WorldObject tool, WorldObject target, Recipe recipe)
        {
            // calculate % success chance
            if (Common.ConfigManager.Config.Server.WorldRuleset != Common.Ruleset.CustomDM)
            {
                var toolWorkmanship = tool.Workmanship ?? 0;
                var itemWorkmanship = target.Workmanship ?? 0;

                var tinkeredCount = target.NumTimesTinkered;

                var materialType = tool.MaterialType ?? MaterialType.Unknown;

                // thanks to Endy's Tinkering Calculator for this formula!
                var attemptMod = TinkeringDifficulty[tinkeredCount];

                double successChance;
                var recipeSkill = (Skill)recipe.Skill;

                var skill = player.GetCreatureSkill(recipeSkill);

                // tinkering skill must be trained
                if (skill.AdvancementClass < SkillAdvancementClass.Trained && Common.ConfigManager.Config.Server.WorldRuleset != Common.Ruleset.CustomDM)
                {
                    player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You are not trained in {skill.Skill.ToSentence()}.", ChatMessageType.Broadcast));
                    return null;
                }

                var salvageMod = GetMaterialMod(materialType);

                var workmanshipMod = 1.0f;
                if (toolWorkmanship >= itemWorkmanship)
                    workmanshipMod = 2.0f;

                var playerCurrentPlusLumAugSkilledCraft = skill.Current + (uint)player.LumAugSkilledCraft;

                var difficulty = (int)Math.Floor(((salvageMod * 5.0f) + (itemWorkmanship * salvageMod * 2.0f) - (toolWorkmanship * workmanshipMod * salvageMod / 5.0f)) * attemptMod);

                successChance = SkillCheck.GetSkillChance((int)playerCurrentPlusLumAugSkilledCraft, difficulty);

                // imbue: divide success by 3
                if (recipe.IsImbuing())
                {
                    successChance /= 3.0f;

                    if (player.AugmentationBonusImbueChance > 0)
                        successChance += player.AugmentationBonusImbueChance * 0.05f;
                }

                // todo: remove this once foolproof salvage recipes are updated
                if (foolproofTinkers.Contains((WeenieClassName)tool.WeenieClassId))
                    successChance = 1.0;

                return successChance;
            }
            else
            {
                return 1.0f;
            }
        }

        /// <summary>
        /// Returns the modifier for a bag of salvaging material
        /// </summary>
        public static float GetMaterialMod(MaterialType material)
        {
            switch (material)
            {
                case MaterialType.Gold:
                case MaterialType.Oak:
                    return 10.0f;

                case MaterialType.Alabaster:
                case MaterialType.ArmoredilloHide:
                case MaterialType.Brass:
                case MaterialType.Bronze:
                case MaterialType.Ceramic:
                case MaterialType.Granite:
                case MaterialType.Linen:
                case MaterialType.Marble:
                case MaterialType.Moonstone:
                case MaterialType.Opal:
                case MaterialType.Pine:
                case MaterialType.ReedSharkHide:
                case MaterialType.Velvet:
                case MaterialType.Wool:
                    return 11.0f;

                case MaterialType.Ebony:
                case MaterialType.GreenGarnet:
                case MaterialType.Iron:
                case MaterialType.Mahogany:
                case MaterialType.Porcelain:
                case MaterialType.Satin:
                case MaterialType.Steel:
                case MaterialType.Teak:
                    return 12.0f;

                case MaterialType.Bloodstone:
                case MaterialType.Carnelian:
                case MaterialType.Citrine:
                case MaterialType.Hematite:
                case MaterialType.LavenderJade:
                case MaterialType.Malachite:
                case MaterialType.RedJade:
                case MaterialType.RoseQuartz:
                    return 25.0f;

                default:
                    return 20.0f;
            }
        }

        /// <summary>
        /// Thanks to Endy's Tinkering Calculator for these values!
        /// </summary>
        public static List<float> TinkeringDifficulty = new List<float>()
        {
            // attempt #
            1.0f,   // 1
            1.1f,   // 2
            1.3f,   // 3
            1.6f,   // 4
            2.0f,   // 5
            2.5f,   // 6
            3.0f,   // 7
            3.5f,   // 8
            4.0f,   // 9
            4.5f    // 10
        };

        public static void ShowDialog(Player player, WorldObject source, WorldObject target, Recipe recipe, double? successChance, bool wieldError = false, bool activateError = false)
        {
            if(recipe == null)
            {
                string message;
                if (source.ItemType == ItemType.TinkeringMaterial && target.ItemType == ItemType.TinkeringMaterial)
                {
                    var materialName = GetMaterialName(source.MaterialType ?? 0);
                    message = $"Combining\n{source.Structure ?? 0} {materialName} of workmanship {source.Workmanship:0.00}\nand\n{target.Structure ?? 0} {materialName} of workmanship {target.Workmanship:0.00}\n";
                }
                else
                {
                    var materialName = GetMaterialName(source.MaterialType ?? 0);
                    var amountPrefix = source.Structure.HasValue ? $"{GetRequiredSalvageAmount(source, target)} " : "";
                    message = $"Applying {amountPrefix}{materialName} of workmanship {source.Workmanship:0.00} to {target.NameWithMaterial}.\n";
                }

                if (!player.ConfirmationManager.EnqueueSend(new Confirmation_CraftInteration(player.Guid, source.Guid, target.Guid), message))
                {
                    player.SendUseDoneEvent(WeenieError.ConfirmationInProgress);
                    return;
                }
                player.SendUseDoneEvent();
                return;
            }

            var msg = "";
            if (successChance.HasValue)
            {
                var percent = successChance.Value * 100;

                // retail messages:

                // You determine that you have a 100 percent chance to succeed.
                // You determine that you have a 99 percent chance to succeed.
                // You determine that you have a 38 percent chance to succeed. 5 percent is due to your augmentation.

                var floorMsg = $"You determine that you have a {percent.Round()} percent chance to succeed.";

                var numAugs = recipe.IsImbuing() ? player.AugmentationBonusImbueChance : 0;

                if (numAugs > 0)
                    floorMsg += $"\n{numAugs * 5} percent is due to your augmentation.";

                msg = floorMsg;

                if (PropertyManager.GetBool("craft_exact_msg").Item)
                {
                    var exactMsg = $"You have a {(float)percent} percent chance of using {source.NameWithMaterial} on {target.NameWithMaterial}.";

                    player.Session.Network.EnqueueSend(new GameMessageSystemChat(exactMsg, ChatMessageType.Craft));
                }
            }

            if (wieldError)
                msg += $"{(msg.Length > 0 ? "\n\n" : "")}Warning: You do not currently meet the requirements to wield the resulting item!\n\n";
            else if (activateError)
                msg += $"{(msg.Length > 0 ? "\n\n" : "")}Warning: You do not currently meet the requirements to activate the resulting item!\n\n";

            if (!player.ConfirmationManager.EnqueueSend(new Confirmation_CraftInteration(player.Guid, source.Guid, target.Guid), msg))
            {
                player.SendUseDoneEvent(WeenieError.ConfirmationInProgress);
                return;
            }

            player.SendUseDoneEvent();
        }

        public static void HandleRecipe(Player player, WorldObject source, WorldObject target, Recipe recipe, double successChance)
        {
            // re-verify
            if (!VerifyRequirements(recipe, player, source, target))
            {
                player.SendWeenieError(WeenieError.YouDoNotPassCraftingRequirements);
                return;
            }

            var roll = ThreadSafeRandom.Next(0.0f, 1.0f);
            var success = roll < successChance;
            log.LogInformation($"Player = { player.Name}; Tool = { source.Name}; Target = { target.Name}; Chance = {successChance}; Roll = {roll}");

            if (recipe.IsImbuing())
            {
                player.ImbueAttempts++;
                if (success) player.ImbueSuccesses++;
            }

            var modified = CreateDestroyItems(player, recipe, source, target, successChance, success);

            if (modified != null)
            {
                if (modified.Contains(source.Guid.Full))
                    UpdateObj(player, source);

                if (modified.Contains(target.Guid.Full))
                    UpdateObj(player, target);
            }

            if (success && recipe.Skill > 0 && recipe.Difficulty > 0)
            {
                var skill = player.GetCreatureSkill((Skill)recipe.Skill);
                Proficiency.OnSuccessUse(player, skill, recipe.Difficulty);
            }
        }

        /// <summary>
        /// Sends an UpdateObj to the client for modified sources / targets
        /// </summary>
        private static void UpdateObj(Player player, WorldObject obj)
        {
            if (Debug)
                Console.WriteLine($"{player.Name}.UpdateObj({obj.Name})");

            player.EnqueueBroadcast(new GameMessageUpdateObject(obj));

            if (obj.CurrentWieldedLocation != null)
            {
                // retail possibly required sources / targets to be in the player's inventory,
                // and not equipped. this scenario might already be prevented beforehand in VerifyUse()
                player.EnqueueBroadcast(new GameMessageObjDescEvent(player));
                return;
            }

            // client automatically moves item to first slot in container
            // when an UpdateObject is sent. we must mimic this process on the server for persistance

            // only run this for items in the player's inventory
            // ie. skip for items on landblock, such as chorizite ore

            var invObj = player.FindObject(obj.Guid.Full, Player.SearchLocations.MyInventory);

            if (invObj != null)
                player.MoveItemToFirstContainerSlot(obj);
        }

        public static bool TryMutateNative(Player player, WorldObject source, WorldObject target, Recipe recipe, uint dataId)
        {
            // legacy method, unused by default
            switch (dataId)
            {
                // armor tinkering
                case 0x38000011:    // Steel
                    target.ArmorLevel += 20;
                    break;

                 // mutations apparently didn't cap to 2.0 here, clamps are applied in damage calculations though

                case 0x38000017:    // Alabaster
                    //target.ArmorModVsPierce = Math.Min((target.ArmorModVsPierce ?? 0) + 0.2f, 2.0f);
                    target.ArmorModVsPierce += 0.2f;
                    break;
                case 0x38000018:    // Bronze
                    //target.ArmorModVsSlash = Math.Min((target.ArmorModVsSlash ?? 0) + 0.2f, 2.0f);
                    target.ArmorModVsSlash += 0.2f;
                    break;
                case 0x38000013:    // Marble
                    //target.ArmorModVsBludgeon = Math.Min((target.ArmorModVsBludgeon ?? 0) + 0.2f, 2.0f);
                    target.ArmorModVsBludgeon += 0.2f;
                    break;
                case 0x38000012:    // ArmoredilloHide
                    //target.ArmorModVsAcid = Math.Min((target.ArmorModVsAcid ?? 0) + 0.4f, 2.0f);
                    target.ArmorModVsAcid += 0.4f;
                    break;
                case 0x38000016:    // Ceramic
                    //target.ArmorModVsFire = Math.Min((target.ArmorModVsFire ?? 0) + 0.4f, 2.0f);
                    target.ArmorModVsFire += 0.4f;
                    break;
                case 0x38000014:    // Wool
                    //target.ArmorModVsCold = Math.Min((target.ArmorModVsCold ?? 0) + 0.4f, 2.0f);
                    target.ArmorModVsCold += 0.4f;
                    break;
                case 0x38000015:    // ReedSharkHide
                    //target.ArmorModVsElectric = Math.Min((target.ArmorModVsElectric ?? 0) + 0.4f, 2.0f);
                    target.ArmorModVsElectric += 0.4f;
                    break;
                case 0x38000038:    // Peridot
                    //AddImbuedEffect(target, ImbuedEffectType.MeleeDefense);
                    target.ImbuedEffect = ImbuedEffectType.MeleeDefense;
                    break;
                case 0x38000039:    // YellowTopaz
                    //AddImbuedEffect(target, ImbuedEffectType.MissileDefense);
                    target.ImbuedEffect = ImbuedEffectType.MissileDefense;
                    break;
                case 0x38000037:    // Zircon
                    //AddImbuedEffect(target, ImbuedEffectType.MagicDefense);
                    target.ImbuedEffect = ImbuedEffectType.MagicDefense;
                    break;

                // item tinkering
                case 0x3800001E:    // Pine
                    //target.Value = (int)Math.Round((target.Value ?? 1) * 0.75f);
                    target.Value = (int?)(target.Value * 0.75f);
                    break;
                case 0x3800001F:    // Gold
                    //target.Value = (int)Math.Round((target.Value ?? 1) * 1.25f);
                    target.Value = (int?)(target.Value * 1.25f);
                    break;
                case 0x38000019:    // Linen
                    //target.EncumbranceVal = (int)Math.Round((target.EncumbranceVal ?? 1) * 0.75f);
                    target.EncumbranceVal = (int?)(target.EncumbranceVal * 0.75f);
                    break;
                // Ivory is handled purely in recipe mod?
                case 0x38000043:    // Leather
                    target.Retained = true;
                    break;
                case 0x3800004E:    // Sandstone: 43 -> 4E
                    target.Retained = false;
                    break;
                case 0x3800002F:    // Moonstone
                    target.ItemMaxMana += 500;
                    break;

                case 0x38000042:
                    switch (target.ItemHeritageGroupRestriction)
                    {
                        case "Aluvian":
                            target.HeritageGroup = HeritageGroup.Aluvian;
                            break;

                        case "Gharu'ndim":
                            target.HeritageGroup = HeritageGroup.Gharundim;
                            break;

                        case "Sho":
                            target.HeritageGroup = HeritageGroup.Sho;
                            break;

                        case "Viamontian":
                            target.HeritageGroup = HeritageGroup.Viamontian;
                            break;
                    }
                    break;

                case 0x38000035:    // Copper

                    // handled in requirements, only here for legacy support?
                    if (target.ItemSkillLimit != Skill.MissileDefense || target.ItemSkillLevelLimit == null)
                        return false;

                    // change activation requirement: missile defense -> melee defense
                    target.ItemSkillLimit = Skill.MeleeDefense;
                    target.ItemSkillLevelLimit = (int)(target.ItemSkillLevelLimit / 0.7f);
                    break;

                case 0x38000034:    // Silver

                    // handled in requirements, only here for legacy support?
                    if (target.ItemSkillLimit != Skill.MeleeDefense || target.ItemSkillLevelLimit == null)
                        return false;

                    // change activation requirement: melee defense -> missile defense
                    target.ItemSkillLimit = Skill.MissileDefense;
                    target.ItemSkillLevelLimit = (int)(target.ItemSkillLevelLimit * 0.7f);
                    break;

                case 0x38000036:    // Silk

                    // remove allegiance rank limit, set difficulty to spellcraft
                    target.ItemAllegianceRankLimit = null;
                    target.ItemDifficulty = target.ItemSpellcraft;
                    break;

                // armatures / trinkets
                // these are handled in recipe mod
                case 0x38000048:    // Amber
                case 0x38000049:    // Diamond
                case 0x38000050:    // GromnieHide
                case 0x38000051:    // Pyreal
                case 0x38000052:    // Ruby
                case 0x38000053:    // Sapphire
                    return false;

                // magic item tinkering

                case 0x38000025: // Sunstone
                    //AddImbuedEffect(target, ImbuedEffectType.ArmorRending);
                    target.ImbuedEffect = ImbuedEffectType.ArmorRending;
                    break;
                case 0x38000024: // FireOpal
                    //AddImbuedEffect(target, ImbuedEffectType.CripplingBlow);
                    target.ImbuedEffect = ImbuedEffectType.CripplingBlow;
                    break;
                case 0x38000023:    // BlackOpal
                    //AddImbuedEffect(target, ImbuedEffectType.CriticalStrike);
                    target.ImbuedEffect = ImbuedEffectType.CriticalStrike;
                    break;
                case 0x3800002E:    // Opal
                    //target.ManaConversionMod += 0.01f;
                    target.ManaConversionMod = (target.ManaConversionMod ?? 0.0f) + 0.01f;
                    break;
                case 0x3800004B:    // GreenGarnet: 44 -> 4B
                    target.ElementalDamageMod = (target.ElementalDamageMod ?? 0.0f) + 0.01f;     // + 1% vs. monsters, + 0.25% vs. players
                    break;

                case 0x38000041:
                    // these are handled in recipe mods already
                    // SmokeyQuartz
                    //AddSpell(player, target, SpellId.CANTRIPCOORDINATION1);
                    // RoseQuartz
                    //AddSpell(player, target, SpellId.CANTRIPQUICKNESS1);
                    // RedJade
                    //AddSpell(player, target, SpellId.CANTRIPHEALTHGAIN1);
                    // Malachite
                    //AddSpell(player, target, SpellId.WarriorsVigor);
                    // LavenderJade
                    //AddSpell(player, target, SpellId.CANTRIPMANAGAIN1);
                    // LapisLazuli
                    //AddSpell(player, target, SpellId.CANTRIPWILLPOWER1);
                    // Hematite
                    //AddSpell(player, target, SpellId.WarriorsVitality);
                    // Citrine
                    //AddSpell(player, target, SpellId.CANTRIPSTAMINAGAIN1);
                    // Carnelian
                    //AddSpell(player, target, SpellId.CANTRIPSTRENGTH1);
                    // Bloodstone
                    //AddSpell(player, target, SpellId.CANTRIPENDURANCE1);
                    // Azurite
                    //AddSpell(player, target, SpellId.WizardsIntellect);
                    // Agate
                    //AddSpell(player, target, SpellId.CANTRIPFOCUS1);

                    target.ImbuedEffect = ImbuedEffectType.Spellbook;
                    break;

                // weapon tinkering

                case 0x3800001A:    // Iron
                    target.Damage += 1;
                    break;
                case 0x3800001B:    // Mahogany
                    target.DamageMod += 0.04f;
                    break;
                case 0x3800001C:    // Granite / Lucky Rabbit's Foot
                    target.DamageVariance *= 0.8f;
                    break;
                case 0x3800001D:    // Oak
                    target.WeaponTime = Math.Max(0, (target.WeaponTime ?? 0) - 50);
                    break;
                case 0x38000020:    // Brass
                    target.WeaponDefense += 0.01f;
                    break;
                case 0x38000021:    // Velvet
                    target.WeaponOffense += 0.01f;
                    break;

                // only 1 imbue can be applied per piece of armor?
                case 0x3800003A:    // Emerald
                    //AddImbuedEffect(target, ImbuedEffectType.AcidRending);
                    target.ImbuedEffect = ImbuedEffectType.AcidRending;
                    break;
                case 0x3800003B:    // WhiteSapphire
                    //AddImbuedEffect(target, ImbuedEffectType.BludgeonRending);
                    target.ImbuedEffect = ImbuedEffectType.BludgeonRending;
                    break;
                case 0x3800003C:    // Aquamarine
                    //AddImbuedEffect(target, ImbuedEffectType.ColdRending);
                    target.ImbuedEffect = ImbuedEffectType.ColdRending;
                    break;
                case 0x3800003D:    // Jet
                    //AddImbuedEffect(target, ImbuedEffectType.ElectricRending);
                    target.ImbuedEffect = ImbuedEffectType.ElectricRending;
                    break;
                case 0x3800003E:    // RedGarnet
                    //AddImbuedEffect(target, ImbuedEffectType.FireRending);
                    target.ImbuedEffect = ImbuedEffectType.FireRending;
                    break;
                case 0x3800003F:    // BlackGarnet
                    //AddImbuedEffect(target, ImbuedEffectType.PierceRending);
                    target.ImbuedEffect = ImbuedEffectType.PierceRending;
                    break;
                case 0x38000040:    // ImperialTopaz
                    //AddImbuedEffect(target, ImbuedEffectType.SlashRending);
                    target.ImbuedEffect = ImbuedEffectType.SlashRending;
                    break;

                // addons

                case 0x3800000F:    // Stamps
                    target.IconOverlayId = target.IconOverlaySecondary;
                    break;

                case 0x38000046:    // Fetish of the Dark Idols

                    // shouldn't exist on player items, but just recreating original script here
                    if (target.ImbuedEffect >= ImbuedEffectType.IgnoreAllArmor)
                        target.ImbuedEffect = ImbuedEffectType.Undef;

                    target.ImbuedEffect |= ImbuedEffectType.IgnoreSomeMagicProjectileDamage;
                    //target.AbsorbMagicDamage = 0.25f;   // not in original mods / mutation?
                    break;

                case 0x39000000:    // Paragon Weapons
                    target.ItemMaxLevel = (target.ItemMaxLevel ?? 0) + 1;
                    target.ItemBaseXp = 2000000000;
                    target.ItemTotalXp = target.ItemTotalXp ?? 0;
                    break;

                default:
                    log.LogError("{PlayerName}.RecipeManager.Tinkering_ModifyItem({SourceName} ({SourceGuid}), {TargetName} ({TargetGuid})) - unknown mutation id: {DataId:X8}", player.Name, source.Name, source.Guid, target.Name, target.Guid, dataId);
                    return false;
            }

            if (incItemTinkered.Contains(dataId))
                HandleTinkerLog(source, target);

            return true;
        }

        // only needed for legacy method
        // ideally this wouldn't even be needed for the legacy method, and recipe.IsTinkering() would suffice
        // however, that would break for rare salvages, which have 0 difficulty and salvage_Type 0
        private static readonly HashSet<uint> incItemTinkered = new HashSet<uint>()
        {
            0x38000011, // Steel
            0x38000012, // Armoredillo Hide
            0x38000013, // Marble
            0x38000014, // Wool
            0x38000015, // Reedshark Hide
            0x38000016, // Ceramic
            0x38000017, // Alabaster
            0x38000018, // Bronze
            0x38000019, // Linen
            0x3800001A, // Iron
            0x3800001B, // Mahogany
            0x3800001C, // Granite
            0x3800001D, // Oak
            0x3800001E, // Pine
            0x3800001F, // Gold
            0x38000020, // Brass
            0x38000021, // Velvet
            0x38000023, // Black Opal
            0x38000024, // Fire Opal
            0x38000025, // Sunstone
            0x3800002E, // Opal
            0x3800002F, // Moonstone
            0x38000034, // Silver
            0x38000035, // Copper
            0x38000036, // Silk
            0x38000037, // Zircon
            0x38000038, // Peridot
            0x38000039, // Yellow Topaz
            0x3800003A, // Emerald
            0x3800003B, // White Sapphire
            0x3800003C, // Aquamarine
            0x3800003D, // Jet
            0x3800003E, // Red Garnet
            0x3800003F, // Black Garnet
            0x38000040, // Imperial Topaz
            0x38000041, // Cantrips
            0x38000042, // Heritage
            0x3800004B, // Green Garnet
        };

        public static int GetHighWorkmanshipJewelryImbueSpell(int spellId)
        {
            switch ((SpellId)spellId)
            {
                case SpellId.CANTRIPSTRENGTH1:
                    return (int)SpellId.CANTRIPSTRENGTH2;
                case SpellId.CANTRIPENDURANCE1:
                    return (int)SpellId.CANTRIPENDURANCE2;
                case SpellId.CANTRIPCOORDINATION1:
                    return (int)SpellId.CANTRIPCOORDINATION2;
                case SpellId.CANTRIPQUICKNESS1:
                    return (int)SpellId.CANTRIPQUICKNESS2;
                case SpellId.CANTRIPFOCUS1:
                    return (int)SpellId.CANTRIPFOCUS2;
                case SpellId.CANTRIPWILLPOWER1:
                    return (int)SpellId.CANTRIPWILLPOWER2;
                case SpellId.CANTRIPHEALTHGAIN1:
                    return (int)SpellId.CANTRIPHEALTHGAIN2;
                case SpellId.CANTRIPSTAMINAGAIN1:
                    return (int)SpellId.CANTRIPSTAMINAGAIN2;
                case SpellId.CANTRIPMANAGAIN1:
                    return (int)SpellId.CANTRIPMANAGAIN2;
                case SpellId.WarriorsVitality:
                    return (int)SpellId.WarriorsGreaterVitality;
                case SpellId.WarriorsVigor:
                    return (int)SpellId.WarriorsGreaterVigor;
                case SpellId.WizardsIntellect:
                    return (int)SpellId.WizardsGreaterIntellect;
                default:
                    return spellId;
            }
        }

        public static void AddSpell(Player player, WorldObject target, SpellId spell, int difficulty = 25)
        {
            target.Biota.GetOrAddKnownSpell((int)spell, target.BiotaDatabaseLock, out _);
            target.ChangesDetected = true;

            if (difficulty != 0)
            {
                target.ItemSpellcraft = (target.ItemSpellcraft ?? 0) + difficulty;
                target.ItemDifficulty = (target.ItemDifficulty ?? 0) + difficulty;
            }
            if (target.UiEffects == null)
            {
                target.UiEffects = UiEffects.Magical;
                player.Session.Network.EnqueueSend(new GameMessagePublicUpdatePropertyInt(target, PropertyInt.UiEffects, (int)target.UiEffects));
            }
        }

        // derrick's input => output mappings
        public static Dictionary<ImbuedEffectType, uint> IconUnderlay = new Dictionary<ImbuedEffectType, uint>()
        {
            { ImbuedEffectType.ColdRending,     0x06003353 },
            { ImbuedEffectType.ElectricRending, 0x06003354 },
            { ImbuedEffectType.AcidRending,     0x06003355 },
            { ImbuedEffectType.ArmorRending,    0x06003356 },
            { ImbuedEffectType.CripplingBlow,   0x06003357 },
            { ImbuedEffectType.CriticalStrike,  0x06003358 },
            { ImbuedEffectType.FireRending,     0x06003359 },
            { ImbuedEffectType.BludgeonRending, 0x0600335a },
            { ImbuedEffectType.PierceRending,   0x0600335b },
            { ImbuedEffectType.SlashRending,    0x0600335c },
        };

        public static ImbuedEffectType GetImbuedEffects(WorldObject target)
        {
            var imbuedEffects = 0;

            imbuedEffects |= target.GetProperty(PropertyInt.ImbuedEffect) ?? 0;
            imbuedEffects |= target.GetProperty(PropertyInt.ImbuedEffect2) ?? 0;
            imbuedEffects |= target.GetProperty(PropertyInt.ImbuedEffect3) ?? 0;
            imbuedEffects |= target.GetProperty(PropertyInt.ImbuedEffect4) ?? 0;
            imbuedEffects |= target.GetProperty(PropertyInt.ImbuedEffect5) ?? 0;

            return (ImbuedEffectType)imbuedEffects;
        }

        private static readonly HashSet<MaterialType> UtilityTinkerMaterials = new HashSet<MaterialType>()
        {
            MaterialType.Silver,
            MaterialType.Copper,
            MaterialType.Pyreal,
            MaterialType.Moonstone,
            MaterialType.Amber,
            MaterialType.Linen,
            MaterialType.Pine,
            MaterialType.Gold,
            MaterialType.Teak,
            MaterialType.Ebony,
            MaterialType.Porcelain,
            MaterialType.Silk,
            MaterialType.Emerald,
            MaterialType.WhiteSapphire,
            MaterialType.Aquamarine,
            MaterialType.Jet,
            MaterialType.RedGarnet,
            MaterialType.BlackGarnet,
            MaterialType.ImperialTopaz,
        };

        private static readonly HashSet<uint> UtilityTinkerMutations = new HashSet<uint>()
        {
            0x38000019, // Linen
            0x3800001E, // Pine
            0x3800001F, // Gold
            0x3800002F, // Moonstone
            0x38000034, // Silver
            0x38000035, // Copper
            0x38000036, // Silk
            0x3800003A, // Emerald
            0x3800003B, // White Sapphire
            0x3800003C, // Aquamarine
            0x3800003D, // Jet
            0x3800003E, // Red Garnet
            0x3800003F, // Black Garnet
            0x38000040, // Imperial Topaz
            0x38000042, // Teak / Porcelain / Ebony
            0x38000103, // Pyreal
            0x38000104, // Amber
        };

        public const float CustomDMIronDamagePercent = 0.12f;
        public const int CustomDMIronMinSingleStrike = 2;
        public const int CustomDMIronMinMultiStrike = 1;
        public const int FullSalvageBagAmount = 100;
        public const int CustomDMSalvagePerCoveredArea = 20;
        public const int CustomDMAmberArmorSalvageAmount = 50;

        public static bool IsFreeTinkerMaterial(MaterialType? material) =>
            material is MaterialType.Ivory or MaterialType.Leather or MaterialType.Sandstone;

        public static bool IsUtilityTinkerMaterial(MaterialType? material) =>
            material.HasValue && UtilityTinkerMaterials.Contains(material.Value);

        public static bool IsUtilityTinkerMutation(uint dataId) =>
            UtilityTinkerMutations.Contains(dataId);

        public static int GetArmorBaseSalvageAmount(WorldObject target)
        {
            if (target == null || target.IsShield || (target.ItemType & ItemType.Vestements) == 0)
                return FullSalvageBagAmount;

            var areas = Creature.CountCoveredBodyAreas(target.ClothingPriority ?? 0);
            if (areas <= 0)
                return FullSalvageBagAmount;

            return Math.Min(FullSalvageBagAmount, areas * CustomDMSalvagePerCoveredArea);
        }

        public static int GetRequiredSalvageAmount(WorldObject source, WorldObject target)
        {
            if (Common.ConfigManager.Config.Server.WorldRuleset != Common.Ruleset.CustomDM || source == null || target == null)
                return FullSalvageBagAmount;

            var material = source.MaterialType;

            if (target.IsShield)
            {
                if (material is MaterialType.Peridot or MaterialType.YellowTopaz or MaterialType.Zircon)
                    return CustomDMSalvagePerCoveredArea;

                return FullSalvageBagAmount;
            }

            if ((target.ItemType & ItemType.Vestements) == 0)
                return FullSalvageBagAmount;

            if (material == MaterialType.Opal)
                return FullSalvageBagAmount;

            // Amber grants +2 spell slots on robes vs +1 on regular armor, so half cost keeps slots per bag equal.
            if (material == MaterialType.Amber)
                return target.IsRobe ? FullSalvageBagAmount : CustomDMAmberArmorSalvageAmount;

            return GetArmorBaseSalvageAmount(target);
        }

        public static bool ConsumeSalvageUnits(WorldObject source, int amount)
        {
            if (source == null || !source.Structure.HasValue || amount <= 0)
                return false;

            var oldStructure = source.Structure.Value;
            if (amount >= oldStructure)
                return false;

            var remaining = oldStructure - amount;
            source.Structure = (ushort)remaining;
            source.Name = $"Salvage ({remaining})";

            if (source.Value.HasValue)
                source.Value = (int)Math.Round(source.Value.Value * ((double)remaining / oldStructure));

            if (source.NumItemsInMaterial.HasValue && source.NumItemsInMaterial.Value > 0 && source.ItemWorkmanship.HasValue)
            {
                var oldNumItems = source.NumItemsInMaterial.Value;
                var oldItemWorkmanship = source.ItemWorkmanship.Value;
                var newNumItems = Math.Max(1, (int)Math.Round(oldNumItems * ((double)remaining / oldStructure)));
                // Integer floor keeps bag workmanship inside its original integer tier so partial consumption never shifts workmanship gates.
                source.ItemWorkmanship = (int)((long)oldItemWorkmanship * newNumItems / oldNumItems);
                source.NumItemsInMaterial = newNumItems;
            }

            return true;
        }

        public static bool VerifyRequirements(Recipe recipe, Player player, WorldObject source, WorldObject target)
        {
            if (!VerifyUse(player, source, target))
                return false;

            if (!player.VerifyGameplayMode(source, target))
            {
                player.Session.Network.EnqueueSend(new GameEventCommunicationTransientString(player.Session, $"These items cannot be used, incompatible gameplay mode!"));
                return false;
            }

            if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM && source.ItemType == ItemType.TinkeringMaterial && target.ItemType == ItemType.TinkeringMaterial)
            {
                // Salvage Combining
                if (source.Structure >= 100)
                {
                    player.Session.Network.EnqueueSend(new GameMessageSystemChat($"The {source.NameWithMaterial} is already complete and cannot be combined.", ChatMessageType.Broadcast));
                    return false;
                }
                else if (target.Structure >= 100)
                {
                    player.Session.Network.EnqueueSend(new GameMessageSystemChat($"The {target.NameWithMaterial} is already complete and cannot be combined.", ChatMessageType.Broadcast));
                    return false;
                }
                else if (source.MaterialType != target.MaterialType)
                {
                    player.Session.Network.EnqueueSend(new GameMessageSystemChat($"Only bags of the same material can be combined.", ChatMessageType.Broadcast));
                    return false;
                }

                return true;
            }

            if (!VerifyRequirements(recipe, player, target, RequirementType.Target)) return false;

            if (!VerifyRequirements(recipe, player, source, RequirementType.Source, target)) return false;

            if (!VerifyRequirements(recipe, player, player, RequirementType.Player)) return false;

            if (recipe.IsTinkering() && Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM)
            {
                if (!IsFreeTinkerMaterial(source.MaterialType))
                {
                    if (IsUtilityTinkerMaterial(source.MaterialType))
                    {
                        if (target.UtilityTinkerCount >= target.MaxUtilityTinkerCount)
                        {
                            player.Session.Network.EnqueueSend(new GameMessageSystemChat($"The {target.NameWithMaterial} cannot receive any more utility tinkers.", ChatMessageType.Broadcast));
                            return false;
                        }
                    }
                    else if (target.NumTimesTinkered >= target.MaxTinkerCount)
                    {
                        player.Session.Network.EnqueueSend(new GameMessageSystemChat($"The {target.NameWithMaterial} cannot be tinkered{(target.NumTimesTinkered > 0 ? " any further." : ".")}", ChatMessageType.Broadcast));
                        return false;
                    }
                }

                if(Math.Floor(source.Workmanship ?? 0) < target.MinSalvageQualityForTinkering)
                {
                    player.Session.Network.EnqueueSend(new GameMessageSystemChat($"The {source.NameWithMaterial} cannot be applied to {target.NameWithMaterial} because its workmanship is not high enough.", ChatMessageType.Broadcast));
                    return false;
                }

                if (target.TinkerLog != null)
                {
                    var tinkerType = (uint?)source.MaterialType ?? source.WeenieClassId;
                    var tinkers = target.TinkerLog.Split(",");
                    var tinkerCount = tinkers.Count(s => s == tinkerType.ToString());

                    if (tinkerCount > 0)
                    {
                        var material = "";
                        if (source.MaterialType == null)
                            material = source.NameWithMaterial;
                        else
                            material = GetMaterialName(source.MaterialType ?? 0);

                        player.Session.Network.EnqueueSend(new GameMessageSystemChat($"The {target.NameWithMaterial} has already been tinkered with {material}.", ChatMessageType.Broadcast));
                        return false;
                    }
                }
            }

            return true;
        }

        public static bool VerifyUse(Player player, WorldObject source, WorldObject target, bool blockWielded = false)
        {
            var usable = source.ItemUseable ?? Usable.Undef;

            if (usable == Usable.Undef)
            {
                log.LogWarning("{PlayerName}.RecipeManager.VerifyUse({SourceName} ({SourceGuid}), {TargetName} ({TargetGuid})) - source not usable, falling back on defaults", player.Name, source.Name, source.Guid, target.Name, target.Guid);

                // re-verify
                if (player.FindObject(source.Guid.Full, Player.SearchLocations.MyInventory) == null)
                    return false;

                // almost always MyInventory, but sometimes can be applied to equipped
                if (!blockWielded && player.FindObject(target.Guid.Full, Player.SearchLocations.MyInventory | Player.SearchLocations.MyEquippedItems) == null)
                    return false;
                else if (blockWielded && player.FindObject(target.Guid.Full, Player.SearchLocations.MyInventory) == null)
                    return false;

                return true;
            }

            var sourceUse = usable.GetSourceFlags();
            var targetUse = usable.GetTargetFlags();

            return VerifyUse(player, source, sourceUse, blockWielded) && VerifyUse(player, target, targetUse, blockWielded);
        }

        public static bool VerifyUse(Player player, WorldObject obj, Usable usable, bool blockWielded = false)
        {
            var searchLocations = Player.SearchLocations.None;

            // TODO: figure out other Usable flags
            if (usable.HasFlag(Usable.Contained))
            {
                searchLocations |= Player.SearchLocations.MyInventory;
                if (!blockWielded)
                    searchLocations |= Player.SearchLocations.MyEquippedItems;
            }
            if (!blockWielded && usable.HasFlag(Usable.Wielded))
                searchLocations |= Player.SearchLocations.MyEquippedItems;
            if (usable.HasFlag(Usable.Remote))
                searchLocations |= Player.SearchLocations.LocationsICanMove;    // TODO: moveto for this type

            return player.FindObject(obj.Guid.Full, searchLocations) != null;
        }

        public static bool Debug = false;

        public static bool VerifyRequirements(Recipe recipe, Player player, WorldObject obj, RequirementType reqType, WorldObject target = null)
        {
            var boolReqs = recipe.RecipeRequirementsBool.Where(i => i.Index == (int)reqType).ToList();
            var intReqs = recipe.RecipeRequirementsInt.Where(i => i.Index == (int)reqType).ToList();
            var floatReqs = recipe.RecipeRequirementsFloat.Where(i => i.Index == (int)reqType).ToList();
            var strReqs = recipe.RecipeRequirementsString.Where(i => i.Index == (int)reqType).ToList();
            var iidReqs = recipe.RecipeRequirementsIID.Where(i => i.Index == (int)reqType).ToList();
            var didReqs = recipe.RecipeRequirementsDID.Where(i => i.Index == (int)reqType).ToList();

            var totalReqs = boolReqs.Count + intReqs.Count + floatReqs.Count + strReqs.Count + iidReqs.Count + didReqs.Count;

            if (Debug && totalReqs > 0)
                Console.WriteLine($"{reqType} Requirements: {totalReqs}");

            foreach (var requirement in boolReqs)
            {
                bool? value = obj.GetProperty((PropertyBool)requirement.Stat);
                double? normalized = value != null ? (double?)Convert.ToDouble(value.Value) : null;

                if (Debug)
                    Console.WriteLine($"PropertyBool.{(PropertyBool)requirement.Stat} {(CompareType)requirement.Enum} {requirement.Value}, current: {value}");

                if (!VerifyRequirement(player, (CompareType)requirement.Enum, normalized, Convert.ToDouble(requirement.Value), requirement.Message))
                    return false;
            }

            foreach (var requirement in intReqs)
            {
                int? value = obj.GetProperty((PropertyInt)requirement.Stat);

                if (recipe.IsTinkering() && (PropertyInt)requirement.Stat == PropertyInt.ItemWorkmanship && obj.TinkerWorkmanshipOverride > 0)
                    value = obj.TinkerWorkmanshipOverride;

                var requiredVal = Convert.ToDouble(requirement.Value);
                var failMsg = requirement.Message;

                if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM &&
                    reqType == RequirementType.Source &&
                    (PropertyInt)requirement.Stat == PropertyInt.Structure &&
                    requirement.Value == FullSalvageBagAmount &&
                    obj.ItemType == ItemType.TinkeringMaterial &&
                    target != null)
                {
                    var requiredSalvage = GetRequiredSalvageAmount(obj, target);
                    if (requiredSalvage < FullSalvageBagAmount)
                    {
                        requiredVal = requiredSalvage;
                        failMsg = $"You need at least {requiredSalvage} units of {GetMaterialName(obj.MaterialType ?? 0)} to tinker the {target.NameWithMaterial}.";
                    }
                }

                double? normalized = value != null ? (double?)Convert.ToDouble(value.Value) : null;

                if (Debug)
                    Console.WriteLine($"PropertyInt.{(PropertyInt)requirement.Stat} {(CompareType)requirement.Enum} {requiredVal}, current: {value}");

                if (!VerifyRequirement(player, (CompareType)requirement.Enum, normalized, requiredVal, failMsg))
                    return false;
            }

            foreach (var requirement in floatReqs)
            {
                double? value = obj.GetProperty((PropertyFloat)requirement.Stat);

                if (Debug)
                    Console.WriteLine($"PropertyFloat.{(PropertyFloat)requirement.Stat} {(CompareType)requirement.Enum} {requirement.Value}, current: {value}");

                if (!VerifyRequirement(player, (CompareType)requirement.Enum, value, requirement.Value, requirement.Message))
                    return false;
            }

            foreach (var requirement in strReqs)
            {
                string value = obj.GetProperty((PropertyString)requirement.Stat);

                if (Debug)
                    Console.WriteLine($"PropertyString.{(PropertyString)requirement.Stat} {(CompareType)requirement.Enum} {requirement.Value}, current: {value}");

                if (!VerifyRequirement(player, (CompareType)requirement.Enum, value, requirement.Value, requirement.Message))
                    return false;
            }

            foreach (var requirement in iidReqs)
            {
                uint? value = obj.GetProperty((PropertyInstanceId)requirement.Stat);
                double? normalized = value != null ? (double?)Convert.ToDouble(value.Value) : null;

                if (Debug)
                    Console.WriteLine($"PropertyInstanceId.{(PropertyInstanceId)requirement.Stat} {(CompareType)requirement.Enum} {requirement.Value}, current: {value}");

                if (!VerifyRequirement(player, (CompareType)requirement.Enum, normalized, Convert.ToDouble(requirement.Value), requirement.Message))
                    return false;
            }

            foreach (var requirement in didReqs)
            {
                uint? value = obj.GetProperty((PropertyDataId)requirement.Stat);
                double? normalized = value != null ? (double?)Convert.ToDouble(value.Value) : null;

                if (Debug)
                    Console.WriteLine($"PropertyDataId.{(PropertyDataId)requirement.Stat} {(CompareType)requirement.Enum} {requirement.Value}, current: {value}");

                if (!VerifyRequirement(player, (CompareType)requirement.Enum, normalized, Convert.ToDouble(requirement.Value), requirement.Message))
                    return false;
            }

            if (Debug && totalReqs > 0)
                Console.WriteLine($"-----");

            return true;
        }

        public static bool VerifyRequirement(Player player, CompareType compareType, double? prop, double val, string failMsg)
        {
            var success = true;

            switch (compareType)
            {
                case CompareType.GreaterThan:
                    if ((prop ?? 0) > val)
                        success = false;
                    break;

                case CompareType.LessThanEqual:
                    if ((prop ?? 0) <= val)
                        success = false;
                    break;

                case CompareType.LessThan:
                    if ((prop ?? 0) < val)
                        success = false;
                    break;

                case CompareType.GreaterThanEqual:
                    if ((prop ?? 0) >= val)
                        success = false;
                    break;

                case CompareType.NotEqual:
                    if ((prop ?? 0) != val)
                        success = false;
                    break;

                case CompareType.NotEqualNotExist:
                    if (prop == null || prop.Value != val)
                        success = false;
                    break;

                case CompareType.Equal:
                    if ((prop ?? 0) == val)
                        success = false;
                    break;

                case CompareType.NotExist:
                    if (prop == null)
                        success = false;
                    break;

                case CompareType.Exist:
                    if (prop != null)
                        success = false;
                    break;

                case CompareType.NotHasBits:
                    if (((int)(prop ?? 0) & (int)val) == 0)
                        success = false;
                    break;

                case CompareType.HasBits:
                    if (((int)(prop ?? 0) & (int)val) == (int)val)
                        success = false;
                    break;
            }

            if (!success)
                player.Session.Network.EnqueueSend(new GameMessageSystemChat(failMsg, ChatMessageType.Craft));

            return success;
        }

        public static bool VerifyRequirement(Player player, CompareType compareType, string prop, string val, string failMsg)
        {
            var success = true;

            switch (compareType)
            {
                case CompareType.NotEqual:
                    if (!(prop ?? "").Equals(val))
                        success = false;
                    break;

                case CompareType.NotEqualNotExist:
                    if (prop == null || !prop.Equals(val))
                        success = false;
                    break;

                case CompareType.Equal:
                    if ((prop ?? "").Equals(val))
                        success = false;
                    break;

                case CompareType.NotExist:
                    if (prop == null)
                        success = false;
                    break;

                case CompareType.Exist:
                    if (prop != null)
                        success = false;
                    break;
            }
            if (!success)
                player.Session.Network.EnqueueSend(new GameMessageSystemChat(failMsg, ChatMessageType.Craft));

            return success;
        }

        /// <summary>
        /// Returns a list of object guids that have been modified
        /// </summary>
        public static HashSet<uint> CreateDestroyItems(Player player, Recipe recipe, WorldObject source, WorldObject target, double successChance, bool success)
        {
            var destroyTargetChance = success ? recipe.SuccessDestroyTargetChance : recipe.FailDestroyTargetChance;
            var destroySourceChance = success ? recipe.SuccessDestroySourceChance : recipe.FailDestroySourceChance;

            var destroyTarget = ThreadSafeRandom.Next(0.0f, 1.0f) < destroyTargetChance;
            var destroySource = ThreadSafeRandom.Next(0.0f, 1.0f) < destroySourceChance;

            var createItem = success ? recipe.SuccessWCID : recipe.FailWCID;
            var createAmount = success ? recipe.SuccessAmount : recipe.FailAmount;

            if (createItem > 0 && DatabaseManager.World.GetCachedWeenie(createItem) == null)
            {
                log.LogError("RecipeManager.CreateDestroyItems: Recipe.Id({Id}) couldn't find {Result}WCID {CreateItem} in database.", recipe.Id, (success ? "Success" : "Fail"), createItem);
                player.Session.Network.EnqueueSend(new GameEventWeenieError(player.Session, WeenieError.CraftGeneralErrorUiMsg));
                return null;
            }

            if (destroyTarget)
            {
                var destroyTargetAmount = success ? recipe.SuccessDestroyTargetAmount : recipe.FailDestroyTargetAmount;
                var destroyTargetMessage = success ? recipe.SuccessDestroyTargetMessage : recipe.FailDestroyTargetMessage;

                if (recipe.IsTinkering() && target.WeenieType == WeenieType.Missile)
                    destroyTargetAmount = (uint)(target.StackSize ?? 1); // Thrown weapons tinkering should destroy the whole stack on failure.

                DestroyItem(player, recipe, target, destroyTargetAmount, destroyTargetMessage);
            }

            var partiallyConsumedSource = false;
            if (destroySource)
            {
                var destroySourceAmount = success ? recipe.SuccessDestroySourceAmount : recipe.FailDestroySourceAmount;
                var destroySourceMessage = success ? recipe.SuccessDestroySourceMessage : recipe.FailDestroySourceMessage;

                var isOwnedSalvage = source.OwnerId == player.Guid.Full || player.GetInventoryItem(source.Guid) != null;
                var requiredSalvage = Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM &&
                    isOwnedSalvage && source.ItemType == ItemType.TinkeringMaterial && (recipe.IsTinkering() || IsFreeTinkerMaterial(source.MaterialType))
                    ? GetRequiredSalvageAmount(source, target) : FullSalvageBagAmount;

                if (requiredSalvage < FullSalvageBagAmount && ConsumeSalvageUnits(source, requiredSalvage))
                {
                    partiallyConsumedSource = true;
                    if (!string.IsNullOrEmpty(destroySourceMessage))
                        player.Session.Network.EnqueueSend(new GameMessageSystemChat(destroySourceMessage, ChatMessageType.Craft));
                }
                else
                    DestroyItem(player, recipe, source, destroySourceAmount, destroySourceMessage);
            }

            WorldObject result = null;

            if (createItem > 0)
            {
                result = CreateItem(player, createItem, createAmount);

                if (destroyTarget && result != null)
                {
                    if (target.ExtraSpellsList != null)
                    {
                        // Transfer spells to the new item.
                        var spells = target.ExtraSpellsList.Split(",");

                        var baseResultItemDifficulty = Math.Max(result.BaseItemDifficultyOverride ?? 0, result.ItemDifficulty ?? 0);
                        var baseResultItemSpellcraft = Math.Max(result.BaseSpellcraftOverride ?? 0, result.ItemSpellcraft ?? 0);
                        var failedSomeTransfers = false;
                        foreach (string spellString in spells)
                        {
                            if (uint.TryParse(spellString, out var spellId))
                            {
                                var data = SpellTransferScroll.InjectSpell(result, (SpellId)spellId);

                                if (data.Result != SpellTransferScroll.InjectSpellResult.Success)
                                    failedSomeTransfers = true;
                            }
                        }

                        if (!failedSomeTransfers) // Transfer our exact rolls to the new item. If we fail any of the transfers for some reason(like the new item already having a stronger spell of the same type) we skip this so the item difficulty can reflect the change.
                        {
                            result.ItemDifficulty = Math.Max(baseResultItemDifficulty, target.ItemDifficulty ?? 0);
                            result.ItemSpellcraft = Math.Max(baseResultItemSpellcraft, target.ItemSpellcraft ?? 0);
                        }

                        // We keep even the spells that failed in the list as the next time the item is changed it has another chance to apply(items like Atlan weapons can be continuously changed and this way the spell survives temporary inactivity)
                        result.ExtraSpellsCount = target.ExtraSpellsCount;
                        result.ExtraSpellsList = target.ExtraSpellsList;
                    }

                    if(target.TinkerLog != null)
                    {
                        var tinkers = target.TinkerLog.Split(",");

                        foreach(var tinker in tinkers)
                        {
                            if (int.TryParse(tinker, out var materialOrWcid))
                            {
                                var wcid = Player.MaterialSalvage.TryGetValue(materialOrWcid, out var salvageWcid) ? (uint)salvageWcid : (uint)materialOrWcid;
                                var salvageBag = WorldObjectFactory.CreateNewWorldObject(wcid);
                                if (salvageBag == null)
                                    continue;

                                var tinkerRecipe = GetRecipe(player, salvageBag, result);
                                if (tinkerRecipe != null)
                                    CreateDestroyItems(player, tinkerRecipe, salvageBag, result, 1, true);
                                else
                                    salvageBag.Destroy();
                            }
                        }

                        // We keep even the tinkers that failed in the list as the next time the item is changed it has another chance to apply(items like Atlan weapons can be continuously changed and this way the tinker survives temporary inactivity)
                        result.NumTimesTinkered = target.NumTimesTinkered;
                        result.TinkerLog = target.TinkerLog;
                    }

                    player.EnqueueBroadcast(new GameMessageUpdateObject(result));
                }
            }

            var modified = ModifyItem(player, recipe, source, target, result, success);

            if (partiallyConsumedSource)
                modified.Add(source.Guid.Full);

            // broadcast different messages based on recipe type
            if (!recipe.IsTinkering())
            {
                var message = success ? recipe.SuccessMessage : recipe.FailMessage;

                player.Session.Network.EnqueueSend(new GameMessageSystemChat(message, ChatMessageType.Craft));

                log.LogInformation("[CRAFTING] {Name} used {SourceNameWithMaterial} on {TargetNameWithMaterial} {SuccessPrefix}successfully. {SourceDestroyed}{TargetDestroyed}| {Message}", player.Name, source.NameWithMaterial, target.NameWithMaterial, (success ? "" : "un"), (destroySource ? $"| {source.NameWithMaterial} was destroyed " : ""), (destroyTarget ? $"| {target.NameWithMaterial} was destroyed " : ""), message);
            }
            else if(source.Workmanship != null)
                BroadcastTinkering(player, source, target, successChance, success);

            return modified;
        }

        public static void BroadcastTinkering(Player player, WorldObject tool, WorldObject target, double chance, bool success)
        {
            // retail AC had some inconsistency with respect to the messages broadcast by tinkering.
            //
            // Largely this revolved around the name of the weenies that represented each of the salvage bags.
            // First, there were name changes that were a result of the client side pre-pending of material type which resulted in bags being named "Salvage", "Salvaged"
            // Second, these bags that were generated from loot by players always ended with the number of materials in the bag, such as (100), (88), (1)
            // while non-lootgen bags did not include the number, so the name of the bag when displayed or broadcast varied like "Steel Salvage (100)", "Steel Salvaged (100)", "Steel Salvage"
            // Third, Foolproof bags, again depending on weenie names, also had their own variations which resulted in display names like "Foolproof Black Garnet Gem", "Zircon Foolproof Zircon", "Imperial Topaz Foolproof Imperial Topaz"
            // in many cases, there are multiple weenies of a particular salvage type, used by various systems, which resulted in each tinker operation having varied output even when doing essentially the same thing
            // Finally, items that were inscribed were surprisingly identified in the broadcast like "Reed Shark Hide Studded Leather Sleeves inscribed by Callaway", "Copper Frost Bow inscribed by Mini Bonsai"
            //
            // ACE output, as seen below, has for the most part standardized the message due to weenie name changes, salvage coding and recipe handling differences
            // 
            var sourceName = Regex.Replace(tool.NameWithMaterial, @" \(\d+\)$", "");

            var msg = $"{player.Name} {(success ? "successfully applies" : "fails to apply")} the {sourceName} (workmanship {(tool.Workmanship ?? 0):#.00}) to the {target.NameWithMaterial}{((target.Inscription != null && target.ScribeName != null) ? $" inscribed by {target.ScribeName}" : "")}.{(!success ? " The target is destroyed." : "")}";

            // send local broadcast
            player.EnqueueBroadcast(new GameMessageSystemChat(msg, ChatMessageType.Craft), WorldObject.LocalBroadcastRange, ChatMessageType.Craft);

            log.LogInformation("[TINKERING] {Msg} | Chance: {Chance}", msg, chance);
        }

        public static WorldObject CreateItem(Player player, uint wcid, uint amount)
        {
            var wo = WorldObjectFactory.CreateNewWorldObject(wcid);

            if (wo == null)
            {
                log.LogWarning("RecipeManager.CreateItem({Name}, {Wcid}, {Amount}): failed to create {Wcid}", player.Name, wcid, amount, wcid);
                return null;
            }

            if (amount > 1)
                wo.SetStackSize((int)amount);

            player.TryCreateInInventoryWithNetworking(wo, out _, true);
            return wo;
        }

        public static void DestroyItem(Player player, Recipe recipe, WorldObject item, uint amount, string msg)
        {
            if (item.OwnerId == player.Guid.Full || player.GetInventoryItem(item.Guid) != null)
            {
                if (!player.TryConsumeFromInventoryWithNetworking(item, (int)amount))
                    log.LogWarning("RecipeManager.DestroyItem({PlayerName}, {ItemName}, {Amount}, {Msg}): failed to remove {ItemName}", player.Name, item.Name, amount, msg, item.Name);
            }
            else if (item.WielderId == player.Guid.Full)
            {
                if (!player.TryDequipObjectWithNetworking(item.Guid, out _, Player.DequipObjectAction.ConsumeItem))
                    log.LogWarning("RecipeManager.DestroyItem({PlayerName}, {ItemName}, {Amount}, {Msg}): failed to remove {ItemName}", player.Name, item.Name, amount, msg, item.Name);
            }
            else
            {
                item.Destroy();
            }
            if (!string.IsNullOrEmpty(msg))
            {
                var destroyMessage = new GameMessageSystemChat(msg, ChatMessageType.Craft);
                player.Session.Network.EnqueueSend(destroyMessage);
            }
        }

        public static WorldObject GetSourceMod(RecipeSourceType sourceType, Player player, WorldObject source)
        {
            switch (sourceType)
            {
                case RecipeSourceType.Player:
                    return player;
                case RecipeSourceType.Source:
                    return source;
            }
            log.LogWarning("RecipeManager.GetSourceMod({SourceType}, {PlayerName}, {SourceName}) - unknown source type", sourceType, player.Name, source.Name);
            return null;
        }

        public static WorldObject GetTargetMod(ModificationType type, WorldObject source, WorldObject target, Player player, WorldObject result)
        {
            switch (type)
            {
                case ModificationType.SuccessSource:
                case ModificationType.FailureSource:
                    return source;

                default:
                    return target;

                case ModificationType.SuccessPlayer:
                case ModificationType.FailurePlayer:
                    return player;

                case ModificationType.SuccessResult:
                case ModificationType.FailureResult:
                    return result ?? target;
            }
        }

        /// <summary>
        /// Returns a list of object guids that have been modified
        /// </summary>
        public static HashSet<uint> ModifyItem(Player player, Recipe recipe, WorldObject source, WorldObject target, WorldObject result, bool success)
        {
            var modified = new HashSet<uint>();

            foreach (var mod in recipe.RecipeMod)
            {
                if (mod.ExecutesOnSuccess != success)
                    continue;

                // adjust vitals
                if (mod.Health != 0)
                    ModifyVital(player, PropertyAttribute2nd.Health, mod.Health);

                if (mod.Stamina != 0)
                    ModifyVital(player, PropertyAttribute2nd.Stamina, mod.Stamina);

                if (mod.Mana != 0)
                    ModifyVital(player, PropertyAttribute2nd.Mana, mod.Mana);

                // apply type mods
                foreach (var boolMod in mod.RecipeModsBool)
                    ModifyBool(player, boolMod, source, target, result, modified);

                foreach (var intMod in mod.RecipeModsInt)
                    ModifyInt(player, intMod, source, target, result, modified);

                foreach (var floatMod in mod.RecipeModsFloat)
                    ModifyFloat(player, floatMod, source, target, result, modified);

                foreach (var stringMod in mod.RecipeModsString)
                    ModifyString(player, stringMod, source, target, result, modified);

                foreach (var iidMod in mod.RecipeModsIID)
                    ModifyInstanceID(player, iidMod, source, target, result, modified);

                foreach (var didMod in mod.RecipeModsDID)
                    ModifyDataID(player, didMod, source, target, result, modified);

                if (mod.WeenieClassId != 0)
                    ModifyWeenieClassId(target, (uint)mod.WeenieClassId, modified);

                // run mutation script, if applicable
                if (mod.DataId != 0)
                    TryMutate(player, source, target, recipe, (uint)mod.DataId, modified);
            }

            return modified;
        }

        private static void ModifyVital(Player player, PropertyAttribute2nd attribute2nd, int value)
        {
            var vital = player.GetCreatureVital(attribute2nd);

            var vitalChange = (uint)Math.Abs(player.UpdateVitalDelta(vital, value));

            if (attribute2nd == PropertyAttribute2nd.Health)
            {
                if (value >= 0)
                    player.DamageHistory.OnHeal(vitalChange);
                else
                    player.DamageHistory.Add(player, DamageType.Health, vitalChange);

                if (player.Health.Current <= 0)
                {
                    // should this be possible?
                    //var lastDamager = player != null ? new DamageHistoryInfo(player) : null;
                    var lastDamager = new DamageHistoryInfo(player);

                    player.OnDeath(lastDamager, DamageType.Health, false);
                    player.Die();
                }
            }
        }

        public static void ModifyBool(Player player, RecipeModsBool boolMod, WorldObject source, WorldObject target, WorldObject result, HashSet<uint> modified)
        {
            var op = (ModificationOperation)boolMod.Enum;
            var prop = (PropertyBool)boolMod.Stat;
            var value = boolMod.Value;

            var targetMod = GetTargetMod((ModificationType)boolMod.Index, source, target, player, result);

            // always SetValue?
            if (op != ModificationOperation.SetValue)
            {
                log.LogWarning("RecipeManager.ModifyBool({SourceName}, {TargetName}): unhandled operation {Op}", source.Name, target.Name, op);
                return;
            }
            player.UpdateProperty(targetMod, prop, value);
            modified.Add(targetMod.Guid.Full);

            if (Debug)
                Console.WriteLine($"{targetMod.Name}.SetProperty({prop}, {value}) - {op}");
        }

        public static void ModifyInt(Player player, RecipeModsInt intMod, WorldObject source, WorldObject target, WorldObject result, HashSet<uint> modified)
        {
            var op = (ModificationOperation)intMod.Enum;
            var prop = (PropertyInt)intMod.Stat;
            var value = intMod.Value;

            var sourceMod = GetSourceMod((RecipeSourceType)intMod.Source, player, source);
            var targetMod = GetTargetMod((ModificationType)intMod.Index, source, target, player, result);

            switch (op)
            {
                case ModificationOperation.SetValue:
                    player.UpdateProperty(targetMod, prop, value);
                    modified.Add(targetMod.Guid.Full);
                    if (Debug) Console.WriteLine($"{targetMod.Name}.SetProperty({prop}, {value}) - {op}");
                    break;
                case ModificationOperation.Add:
                    player.UpdateProperty(targetMod, prop, (targetMod.GetProperty(prop) ?? 0) + value);
                    modified.Add(targetMod.Guid.Full);
                    if (Debug) Console.WriteLine($"{targetMod.Name}.IncProperty({prop}, {value}) - {op}");
                    break;
                case ModificationOperation.CopyFromSourceToTarget:
                    player.UpdateProperty(target, prop, sourceMod.GetProperty(prop) ?? 0);
                    modified.Add(target.Guid.Full);
                    if (Debug) Console.WriteLine($"{target.Name}.SetProperty({prop}, {sourceMod.GetProperty(prop) ?? 0}) - {op}");
                    break;
                case ModificationOperation.CopyFromSourceToResult:
                    player.UpdateProperty(result, prop, player.GetProperty(prop) ?? 0);     // ??
                    modified.Add(result.Guid.Full);
                    if (Debug) Console.WriteLine($"{result.Name}.SetProperty({prop}, {player.GetProperty(prop) ?? 0}) - {op}");
                    break;
                case ModificationOperation.AddSpell:
                    var spellToAdd = intMod.Stat;
                    if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM && source.ItemType == ItemType.TinkeringMaterial && Math.Floor(source.Workmanship ?? 0) >= 8)
                        spellToAdd = GetHighWorkmanshipJewelryImbueSpell(spellToAdd);
                    targetMod.Biota.GetOrAddKnownSpell(spellToAdd, target.BiotaDatabaseLock, out var added);
                    modified.Add(targetMod.Guid.Full);
                    if (added)
                        targetMod.ChangesDetected = true;
                    if (Debug) Console.WriteLine($"{targetMod.Name}.AddSpell({spellToAdd}) - {op}");
                    break;
                case ModificationOperation.SetBitsOn:
                    var bits = targetMod.GetProperty(prop) ?? 0;
                    bits |= value;
                    player.UpdateProperty(targetMod, prop, bits);
                    modified.Add(targetMod.Guid.Full);
                    if (Debug) Console.WriteLine($"{targetMod.Name}.SetProperty({prop}, 0x{bits:X}) - {op}");
                    break;
                case ModificationOperation.SetBitsOff:
                    bits = targetMod.GetProperty(prop) ?? 0;
                    bits &= ~value;
                    player.UpdateProperty(targetMod, prop, bits);
                    modified.Add(targetMod.Guid.Full);
                    if (Debug) Console.WriteLine($"{targetMod.Name}.SetProperty({prop}, 0x{bits:X}) - {op}");
                    break;
                default:
                    log.LogWarning("RecipeManager.ModifyInt({SourceName}, {TargetName}): unhandled operation {Op}", source.Name, target.Name, op);
                    break;
            }
        }

        public static void ModifyFloat(Player player, RecipeModsFloat floatMod, WorldObject source, WorldObject target, WorldObject result, HashSet<uint> modified)
        {
            var op = (ModificationOperation)floatMod.Enum;
            var prop = (PropertyFloat)floatMod.Stat;
            var value = floatMod.Value;

            var sourceMod = GetSourceMod((RecipeSourceType)floatMod.Source, player, source);
            var targetMod = GetTargetMod((ModificationType)floatMod.Index, source, target, player, result);

            switch (op)
            {
                case ModificationOperation.SetValue:
                    player.UpdateProperty(targetMod, prop, value);
                    modified.Add(targetMod.Guid.Full);
                    if (Debug) Console.WriteLine($"{targetMod.Name}.SetProperty({prop}, {value}) - {op}");
                    break;
                case ModificationOperation.Add:
                    player.UpdateProperty(targetMod, prop, (targetMod.GetProperty(prop) ?? 0) + value);
                    modified.Add(targetMod.Guid.Full);
                    if (Debug) Console.WriteLine($"{targetMod.Name}.IncProperty({prop}, {value}) - {op}");
                    break;
                case ModificationOperation.CopyFromSourceToTarget:
                    player.UpdateProperty(target, prop, sourceMod.GetProperty(prop) ?? 0);
                    modified.Add(target.Guid.Full);
                    if (Debug) Console.WriteLine($"{target.Name}.SetProperty({prop}, {sourceMod.GetProperty(prop) ?? 0}) - {op}");
                    break;
                case ModificationOperation.CopyFromSourceToResult:
                    player.UpdateProperty(result, prop, player.GetProperty(prop) ?? 0);
                    modified.Add(result.Guid.Full);
                    if (Debug) Console.WriteLine($"{result.Name}.SetProperty({prop}, {player.GetProperty(prop) ?? 0}) - {op}");
                    break;
                default:
                    log.LogWarning("RecipeManager.ModifyFloat({SourceName}, {TargetName}): unhandled operation {Op}", source.Name, target.Name, op);
                    break;
            }
        }

        public static void ModifyString(Player player, RecipeModsString stringMod, WorldObject source, WorldObject target, WorldObject result, HashSet<uint> modified)
        {
            var op = (ModificationOperation)stringMod.Enum;
            var prop = (PropertyString)stringMod.Stat;
            var value = stringMod.Value;

            var sourceMod = GetSourceMod((RecipeSourceType)stringMod.Source, player, source);
            var targetMod = GetTargetMod((ModificationType)stringMod.Index, source, target, player, result);

            switch (op)
            {
                case ModificationOperation.SetValue:
                    player.UpdateProperty(targetMod, prop, value);
                    modified.Add(targetMod.Guid.Full);
                    if (Debug) Console.WriteLine($"{targetMod.Name}.SetProperty({prop}, {value}) - {op}");
                    break;
                case ModificationOperation.CopyFromSourceToTarget:
                    player.UpdateProperty(target, prop, sourceMod.GetProperty(prop) ?? sourceMod.Name);
                    modified.Add(target.Guid.Full);
                    if (Debug) Console.WriteLine($"{target.Name}.SetProperty({prop}, {sourceMod.GetProperty(prop) ?? sourceMod.Name}) - {op}");
                    break;
                case ModificationOperation.CopyFromSourceToResult:
                    player.UpdateProperty(result, prop, player.GetProperty(prop) ?? player.Name);
                    modified.Add(result.Guid.Full);
                    if (Debug) Console.WriteLine($"{result.Name}.SetProperty({prop}, {player.GetProperty(prop) ?? player.Name}) - {op}");
                    break;
                default:
                    log.LogWarning("RecipeManager.ModifyString({SourceName}, {TargetName}): unhandled operation {Op}", source.Name, target.Name, op);
                    break;
            }
        }

        public static void ModifyInstanceID(Player player, RecipeModsIID iidMod, WorldObject source, WorldObject target, WorldObject result, HashSet<uint> modified)
        {
            var op = (ModificationOperation)iidMod.Enum;
            var prop = (PropertyInstanceId)iidMod.Stat;
            var value = iidMod.Value;

            var sourceMod = GetSourceMod((RecipeSourceType)iidMod.Source, player, source);
            var targetMod = GetTargetMod((ModificationType)iidMod.Index, source, target, player, result);

            switch (op)
            {
                case ModificationOperation.SetValue:
                    player.UpdateProperty(targetMod, prop, value);
                    modified.Add(targetMod.Guid.Full);
                    if (Debug) Console.WriteLine($"{targetMod.Name}.SetProperty({prop}, {value}) - {op}");
                    break;
                case ModificationOperation.CopyFromSourceToTarget:
                    player.UpdateProperty(target, prop, ModifyInstanceIDRuleSet(prop, sourceMod, targetMod));
                    modified.Add(target.Guid.Full);
                    if (Debug) Console.WriteLine($"{target.Name}.SetProperty({prop}, {ModifyInstanceIDRuleSet(prop, sourceMod, targetMod)}) - {op}");
                    break;
                case ModificationOperation.CopyFromSourceToResult:
                    player.UpdateProperty(result, prop, ModifyInstanceIDRuleSet(prop, player, targetMod));     // ??
                    modified.Add(result.Guid.Full);
                    if (Debug) Console.WriteLine($"{result.Name}.SetProperty({prop}, {ModifyInstanceIDRuleSet(prop, player, targetMod)}) - {op}");
                    break;
                default:
                    log.LogWarning("RecipeManager.ModifyInstanceID({SourceName}, {TargetName}): unhandled operation {Op}", source.Name, target.Name, op);
                    break;
            }
        }

        private static uint ModifyInstanceIDRuleSet(PropertyInstanceId property, WorldObject sourceMod, WorldObject targetMod)
        {
            switch (property)
            {
                case PropertyInstanceId.AllowedWielder:
                case PropertyInstanceId.AllowedActivator:
                    return sourceMod.Guid.Full;
                default:
                    break;
            }

            return sourceMod.GetProperty(property) ?? 0;
        }

        public static void ModifyDataID(Player player, RecipeModsDID didMod, WorldObject source, WorldObject target, WorldObject result, HashSet<uint> modified)
        {
            var op = (ModificationOperation)didMod.Enum;
            var prop = (PropertyDataId)didMod.Stat;
            var value = didMod.Value;

            var sourceMod = GetSourceMod((RecipeSourceType)didMod.Source, player, source);
            var targetMod = GetTargetMod((ModificationType)didMod.Index, source, target, player, result);

            switch (op)
            {
                case ModificationOperation.SetValue:
                    player.UpdateProperty(targetMod, prop, value);
                    modified.Add(targetMod.Guid.Full);
                    if (Debug) Console.WriteLine($"{targetMod.Name}.SetProperty({prop}, {value}) - {op}");
                    break;
                case ModificationOperation.CopyFromSourceToTarget:
                    player.UpdateProperty(target, prop, sourceMod.GetProperty(prop) ?? 0);
                    modified.Add(target.Guid.Full);
                    if (Debug) Console.WriteLine($"{target.Name}.SetProperty({prop}, {sourceMod.GetProperty(prop) ?? 0}) - {op}");
                    break;
                case ModificationOperation.CopyFromSourceToResult:
                    player.UpdateProperty(result, prop, player.GetProperty(prop) ?? 0);
                    modified.Add(result.Guid.Full);
                    if (Debug) Console.WriteLine($"{result.Name}.SetProperty({prop}, {player.GetProperty(prop) ?? 0}) - {op}");
                    break;
                default:
                    log.LogWarning("RecipeManager.ModifyDataID({SourceName}, {TargetName}): unhandled operation {Op}", source.Name, target.Name, op);
                    break;
            }
        }

        private static void ModifyWeenieClassId(WorldObject target, uint weenieClassId, HashSet<uint> modified)
        {
            var newWeenie = DatabaseManager.World.GetCachedWeenie(weenieClassId);
            var oldWeenie = DatabaseManager.World.GetCachedWeenie(target.Biota.WeenieClassId);

            switch (target.ItemType)
            {
                case ItemType.MeleeWeapon:
                case ItemType.MissileWeapon:
                case ItemType.Caster:
                    ModifyWeenieWeapon(target, newWeenie);
                    break;
                default:
                    log.LogError($"RecipeManager.ModifyWeenieClassId({target.Guid}, {weenieClassId}) Unsupported ItemType: {target.ItemType}");
                    return;
            }

            target.Biota.WeenieClassId = weenieClassId;
            ModifyWeenieName(target, oldWeenie, newWeenie);
            ModifyWeenieDescription(target, oldWeenie, newWeenie);

            modified.Add(target.Guid.Full);
        }

        private static void ModifyWeenieName(WorldObject target, Weenie oldWeenie, Weenie newWeenie)
        {
            var previousWeenieName = oldWeenie.GetProperty(PropertyString.Name);
            var newWeenieName = newWeenie.GetProperty(PropertyString.Name);

            var previousTargetName = target.GetProperty(PropertyString.Name);
            var newTargetName = previousTargetName.Replace(previousWeenieName, newWeenieName);

            target.SetProperty(PropertyString.Name, newTargetName);
        }

        private static void ModifyWeenieDescription(WorldObject target, Weenie oldWeenie, Weenie newWeenie)
        {
            var previousWeenieName = oldWeenie.GetProperty(PropertyString.Name);
            var newWeenieName = newWeenie.GetProperty(PropertyString.Name);

            var previousTargetDesc = target.GetProperty(PropertyString.LongDesc);
            if (string.IsNullOrEmpty(previousTargetDesc) || string.IsNullOrEmpty(previousWeenieName) || string.IsNullOrEmpty(newWeenieName))
                return;

            var newTargetDesc = previousTargetDesc.Replace(previousWeenieName, newWeenieName);

            target.SetProperty(PropertyString.LongDesc, newTargetDesc);
        }

        private static void ModifyWeenieWeapon(WorldObject target, Weenie newWeenie)
        {
            var newDamageType = newWeenie.GetProperty(PropertyInt.DamageType);
            var newUiEffects = newWeenie.GetProperty(PropertyInt.UiEffects);
            var newSetup = newWeenie.GetProperty(PropertyDataId.Setup);

            if (newDamageType != null)
                target.SetProperty(PropertyInt.DamageType, (int)newDamageType);
            else
                target.RemoveProperty(PropertyInt.DamageType);

            if (newUiEffects != null)
                target.SetProperty(PropertyInt.UiEffects, (int)newUiEffects);
            else if (target.ProcSpell != null || target.Biota.HasKnownSpell(target.BiotaDatabaseLock))
                target.SetProperty(PropertyInt.UiEffects, (int)UiEffects.Magical);
            else
                target.RemoveProperty(PropertyInt.UiEffects);

            if (newSetup != null)
                target.SetProperty(PropertyDataId.Setup, (uint)newSetup);
            else
                target.RemoveProperty(PropertyDataId.Setup);
        }
        /// <summary>
        /// flag to use c# logic instead of mutate script logic
        /// </summary>
        //private static readonly bool useMutateNative = false;

        public static bool TryMutate(Player player, WorldObject source, WorldObject target, Recipe recipe, uint dataId, HashSet<uint> modified)
        {
            //if (useMutateNative)
            //    return TryMutateNative(player, source, target, recipe, dataId);

            var numTimesTinkered = target.NumTimesTinkered;
            var skipMutateScript = false;
            var result = false;
            switch (dataId)
            {
                case 0x38000021: // Velvet
                    if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM && target is Caster && target.WeaponOffense == null)
                        target.WeaponOffense = 1.0;
                    break;
                case 0x38000011: // Steel
                    if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM)
                    {
                        skipMutateScript = true;

                        var currentAL = target.ArmorLevel ?? 0;
                        var newAL = (int)Math.Floor(currentAL * 1.25f);
                        if (newAL - currentAL < 20)
                            newAL = currentAL + 20;

                        target.ArmorLevel = newAL;
                        target.NumTimesTinkered++;
                        result = true;
                    }
                    break;
                case 0x3800001A: // Iron
                    if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM)
                    {
                        skipMutateScript = true;

                        var currentDamage = target.Damage ?? 0;
                        var numStrikes = target.GetWeaponMaxStrikes();
                        var isSingleStrike = numStrikes == 1 || (target.IsTwoHanded && !target.W_AttackType.IsMultiStrike());
                        var minBonus = isSingleStrike ? CustomDMIronMinSingleStrike : CustomDMIronMinMultiStrike;
                        var bonus = Math.Max(minBonus, (int)Math.Round(currentDamage * CustomDMIronDamagePercent, MidpointRounding.AwayFromZero));

                        target.Damage = currentDamage + bonus;
                        target.NumTimesTinkered++;
                        result = true;
                    }
                    break;
                case 0x3800001F: // Gold
                    if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM)
                    {
                        skipMutateScript = true;

                        var currentValue = target.Value ?? 0;
                        var newValue = currentValue * 2;
                        if (newValue - currentValue < 5000)
                            newValue = currentValue + 5000;

                        target.Value = newValue;
                        target.OriginalValue += newValue - currentValue;
                        result = true;
                    }
                    break;
                case 0x3800002F: // Moonstone
                    if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM)
                    {
                        skipMutateScript = true;

                        var currentMana = target.ItemMaxMana ?? 0;
                        var newMana = currentMana * 2;
                        if (newMana - currentMana < 500)
                            newMana = currentMana + 500;

                        target.ItemMaxMana = newMana;
                        result = true;
                    }
                    break;
                case 0x38000042: // Teak, Porcelain, Ebony
                    switch (target.ItemHeritageGroupRestriction)
                    {
                        case "Aluvian":
                            target.HeritageGroup = HeritageGroup.Aluvian;
                            break;

                        case "Gharu'ndim":
                            target.HeritageGroup = HeritageGroup.Gharundim;
                            break;

                        case "Sho":
                            target.HeritageGroup = HeritageGroup.Sho;
                            break;

                        case "Viamontian":
                            target.HeritageGroup = HeritageGroup.Viamontian;
                            break;
                    }
                    break;
                case 0x3800003A: // Emerald
                case 0x3800003B: // White Sapphire
                case 0x3800003C: // Aquamarine
                case 0x3800003D: // Jet
                case 0x3800003E: // Red Garnet
                case 0x3800003F: // Black Garnet
                case 0x38000040: // Imperial Topaz
                    if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM)
                    {
                        // If weapon is resistance cleaving update cleaving element to match new weapon element.
                        if (target.ResistanceModifierType.HasValue && target.ResistanceModifierType != DamageType.Undef && target.ResistanceModifierType != DamageType.All)
                            target.ResistanceModifierType = target.W_DamageType;
                    }
                    break;
                case 0x38000034:    // Silver
                    if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM)
                    {
                        skipMutateScript = true;

                        if (target.ItemDifficulty.HasValue)
                            target.ItemDifficulty = Math.Max(target.ItemDifficulty.Value - 10, 0);
                        target.ManaRate *= 2.0f;

                        result = true;
                    }
                    break;

                case 0x38000035:    // Copper
                    if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM)
                    {
                        skipMutateScript = true;

                        if(target.ItemDifficulty.HasValue)
                            target.ItemDifficulty = Math.Max(target.ItemDifficulty.Value - 5, 0);

                        result = true;
                    }
                    break;

                case 0x38000103:    // Pyreal
                    if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM)
                    {
                        skipMutateScript = true;

                        target.ManaRate *= 0.5f;

                        result = true;
                    }
                    break;

                case 0x38000104:    // Amber
                    if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM)
                    {
                        skipMutateScript = true;

                        var slotCount = target.MaxExtraSpellsCount;

                        if (!target.IsRobe)
                            target.ExtraSpellsMaxOverride = slotCount + 1;
                        else
                            target.ExtraSpellsMaxOverride = slotCount + 2;

                        result = true;
                    }
                    break;
            }

            if (!skipMutateScript)
            {
                var mutationScript = MutationCache.GetMutation(dataId);

                if (mutationScript == null)
                {
                    log.LogError($"RecipeManager.TryApplyMutation({dataId:X8}, {target.Name}) - couldn't find mutation script");
                    return false;
                }

                result = mutationScript.TryMutate(target);
            }

            var isCustomDMUtility = Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM && IsUtilityTinkerMutation(dataId);
            if (isCustomDMUtility && target.NumTimesTinkered != numTimesTinkered)
                target.NumTimesTinkered = numTimesTinkered;

            if (numTimesTinkered != target.NumTimesTinkered || (isCustomDMUtility && result))
                HandleTinkerLog(source, target);

            modified.Add(target.Guid.Full);

            return result;
        }

        private static void HandleTinkerLog(WorldObject source, WorldObject target)
        {
            if (source == null)
                return;

            if (target.TinkerLog != null)
                target.TinkerLog += ",";

            target.TinkerLog += (uint?)source.MaterialType ?? source.WeenieClassId;
        }

        public static uint MaterialDualDID = 0x27000000;

        public static string GetMaterialName(MaterialType materialType)
        {
            var dualDIDs = DatManager.PortalDat.ReadFromDat<DualDidMapper>(MaterialDualDID);

            if (!dualDIDs.ClientEnumToName.TryGetValue((uint)materialType, out var materialName))
            {
                log.LogError("RecipeManager.GetMaterialName({MaterialType}): couldn't find material name", materialType);
                return materialType.ToString();
            }
            return materialName.Replace("_", " ");
        }

        public static void AttemptCombineSalvageBags(Player player, WorldObject source, WorldObject target, bool confirmed = false)
        {
            // verify requirements
            if (!VerifyRequirements(null, player, source, target))
            {
                player.SendUseDoneEvent(WeenieError.YouDoNotPassCraftingRequirements);
                return;
            }

            var showDialog = player.GetCharacterOption(CharacterOption.UseCraftingChanceOfSuccessDialog);

            var motionCommand = MotionCommand.ClapHands;

            var actionChain = new ActionChain();
            var nextUseTime = 0.0f;

            player.IsBusy = true;

            if (PropertyManager.GetBool("allow_combat_mode_crafting").Item && player.CombatMode != CombatMode.NonCombat)
            {
                // Drop out of combat mode.  This depends on the server property "allow_combat_mode_craft" being True.
                // If not, this action would have aborted due to not being in NonCombat mode.
                var stanceTime = player.SetCombatMode(CombatMode.NonCombat);
                actionChain.AddDelaySeconds(stanceTime);

                nextUseTime += stanceTime;
            }

            var motion = new Motion(player, motionCommand);
            var currentStance = player.CurrentMotionState.Stance; // expected to be MotionStance.NonCombat
            var clapTime = !confirmed ? Physics.Animation.MotionTable.GetAnimationLength(player.MotionTableId, currentStance, motionCommand) : 0.0f;

            if (!confirmed)
            {
                actionChain.AddAction(player, () => player.SendMotionAsCommands(motionCommand, currentStance));
                actionChain.AddDelaySeconds(clapTime);

                nextUseTime += clapTime;
            }

            if (showDialog && !confirmed)
            {
                actionChain.AddAction(player, () => ShowDialog(player, source, target, null, 1));
                actionChain.AddAction(player, () => player.IsBusy = false);
            }
            else
            {
                actionChain.AddAction(player, () => CombineSalvageBags(player, source, target));

                actionChain.AddAction(player, () =>
                {
                    if (!showDialog)
                        player.SendUseDoneEvent();

                    player.IsBusy = false;
                });
            }

            actionChain.EnqueueChain();

            player.NextUseTime = DateTime.UtcNow.AddSeconds(nextUseTime);
        }

        public static void CombineSalvageBags(Player player, WorldObject source, WorldObject target)
        {
            var amount = source.Structure.Value;
            var added = player.TryAddSalvage(target, source, amount);
            var remaining = amount - added;

            var valueFactor = (float)added / amount;
            var addedValue = (int)Math.Round((source.Value ?? 0) * valueFactor);
            target.Value = Math.Min((target.Value ?? 0) + addedValue, 75000);
            UpdateObj(player, target);

            if (remaining > 0)
            {
                source.Structure = (ushort)remaining;
                source.Value -= addedValue;
                source.Name = $"Salvage ({remaining})";
                UpdateObj(player, source);
            }
            else
                player.TryConsumeFromInventoryWithNetworking(source);
        }

        // todo: remove this once foolproof salvage recipes are updated
        private static readonly HashSet<WeenieClassName> foolproofTinkers = new HashSet<WeenieClassName>()
        {
            // rare foolproof
            WeenieClassName.W_MATERIALRAREFOOLPROOFAQUAMARINE_CLASS,
            WeenieClassName.W_MATERIALRAREFOOLPROOFBLACKGARNET_CLASS,
            WeenieClassName.W_MATERIALRAREFOOLPROOFBLACKOPAL_CLASS,
            WeenieClassName.W_MATERIALRAREFOOLPROOFEMERALD_CLASS,
            WeenieClassName.W_MATERIALRAREFOOLPROOFFIREOPAL_CLASS,
            WeenieClassName.W_MATERIALRAREFOOLPROOFIMPERIALTOPAZ_CLASS,
            WeenieClassName.W_MATERIALRAREFOOLPROOFJET_CLASS,
            WeenieClassName.W_MATERIALRAREFOOLPROOFPERIDOT_CLASS,
            WeenieClassName.W_MATERIALRAREFOOLPROOFREDGARNET_CLASS,
            WeenieClassName.W_MATERIALRAREFOOLPROOFSUNSTONE_CLASS,
            WeenieClassName.W_MATERIALRAREFOOLPROOFWHITESAPPHIRE_CLASS,
            WeenieClassName.W_MATERIALRAREFOOLPROOFYELLOWTOPAZ_CLASS,
            WeenieClassName.W_MATERIALRAREFOOLPROOFZIRCON_CLASS,

            // regular foolproof
            WeenieClassName.W_MATERIALACE36619FOOLPROOFAQUAMARINE,
            WeenieClassName.W_MATERIALACE36620FOOLPROOFBLACKGARNET,
            WeenieClassName.W_MATERIALACE36621FOOLPROOFBLACKOPAL,
            WeenieClassName.W_MATERIALACE36622FOOLPROOFEMERALD,
            WeenieClassName.W_MATERIALACE36623FOOLPROOFFIREOPAL,
            WeenieClassName.W_MATERIALACE36624FOOLPROOFIMPERIALTOPAZ,
            WeenieClassName.W_MATERIALACE36625FOOLPROOFJET,
            WeenieClassName.W_MATERIALACE36626FOOLPROOFREDGARNET,
            WeenieClassName.W_MATERIALACE36627FOOLPROOFSUNSTONE,
            WeenieClassName.W_MATERIALACE36628FOOLPROOFWHITESAPPHIRE,
            WeenieClassName.W_MATERIALACE36634FOOLPROOFPERIDOT,
            WeenieClassName.W_MATERIALACE36635FOOLPROOFYELLOWTOPAZ,
            WeenieClassName.W_MATERIALACE36636FOOLPROOFZIRCON,
        };
    }

    public static class RecipeExtensions
    {
        public static bool IsTinkering(this Recipe recipe)
        {
            return recipe.SalvageType > 0;
        }

        public static bool IsImbuing(this Recipe recipe)
        {
            return recipe.SalvageType == 2;
        }
    }
}
