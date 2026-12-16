using System;

using Microsoft.Extensions.Logging;

using ACE.Common.Logging;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.Physics;
using ACE.Server.Factories;
using ACE.Server.WorldObjects.Entity;

namespace ACE.Server.WorldObjects
{
    public class Food : Stackable
    {
        private static readonly ILogger log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>
        /// A new biota be created taking all of its values from weenie.
        /// </summary>
        public Food(Weenie weenie, ObjectGuid guid) : base(weenie, guid)
        {
            SetEphemeralValues();
        }

        /// <summary>
        /// Restore a WorldObject from the database.
        /// </summary>
        public Food(Biota biota) : base(biota)
        {
            SetEphemeralValues();
        }

        private void SetEphemeralValues()
        {
            ObjectDescriptionFlags |= ObjectDescriptionFlag.Food;
        }

        /// <summary>
        /// This is raised by Player.HandleActionUseItem.<para />
        /// The item should be in the players possession.
        /// </summary>
        public override void ActOnUse(WorldObject activator)
        {
            if (!(activator is Player player))
                return;

            if (player.IsBusy || player.Teleporting || player.suicideInProgress)
            {
                player.SendWeenieError(WeenieError.YoureTooBusy);
                return;
            }

            if (player.IsJumping)
            {
                player.SendWeenieError(WeenieError.YouCantDoThatWhileInTheAir);
                return;
            }

            var motionCommand = GetUseSound() == Sound.Eat1 ? MotionCommand.Eat : MotionCommand.Drink;

            player.ApplyConsumable(motionCommand, () => ApplyConsumable(player));

            player.EnchantmentManager.StartCooldown(this);
        }

        /// <summary>
        /// Applies the boost from the consumable, broadcasts the sound,
        /// sends message to player, and consumes from inventory
        /// </summary>
        public void ApplyConsumable(Player player)
        {
            if (player.IsDead) return;

            // verify item is still valid
            if (player.FindObject(Guid.Full, Player.SearchLocations.MyInventory) == null)
            {
                //player.SendWeenieError(WeenieError.ObjectGone);   // results in 'Unable to move object!' transient error
                player.SendTransientError($"Cannot find the {Name}");   // custom message
                return;
            }

            // trying to use a dispel potion while pk timer is active
            // send error message and cancel - do not consume item
            if (SpellDID != null)
            {
                var spell = new Spell(SpellDID.Value);

                if (spell.MetaSpellType == SpellType.Dispel && !VerifyDispelPKStatus(this, player))
                    return;
            }

            if (BoosterEnum != PropertyAttribute2nd.Undef)
            {
                BoostVital(player);
            }

            if (SpellDID != null)
            {
                CastSpell(player);
            }

            if ((ExtraHealthRegenPool ?? 0) != 0)
                AddExtraRegen(player, player.GetCreatureVital(PropertyAttribute2nd.Health));

            if ((ExtraStaminaRegenPool ?? 0) != 0)
                AddExtraRegen(player, player.GetCreatureVital(PropertyAttribute2nd.Stamina));

            if ((ExtraManaRegenPool ?? 0) != 0)
                AddExtraRegen(player, player.GetCreatureVital(PropertyAttribute2nd.Mana));

            var soundEvent = new GameMessageSound(player.Guid, GetUseSound(), 1.0f);
            player.EnqueueBroadcast(soundEvent);

            if (!UnlimitedUse)
			{
	            player.TryConsumeFromInventoryWithNetworking(this, 1);
	
	            if (EmptyId != 0)
	            {
	                // We have an empty version.
	                var wo = WorldObjectFactory.CreateNewWorldObject((uint)EmptyId);
	
	                if (wo != null)
	                {
	                    if (!player.TryCreateInInventoryWithNetworking(wo, out _, true))
	                        wo.Destroy();
	                }
	            }
        	}
        }

        public const float FoodCookingSlope = 0.003f;
        public const float CustomDMInstantPotionCookingSlope = 0.0015f;

        public float GetCookingMod(Player player, int? difficultyOverride = null, bool isInstantPotion = false)
        {
            var skillMod = 1.0f;
            var playerSkill = player.GetCreatureSkill(Skill.Cooking);
            if (playerSkill.AdvancementClass >= SkillAdvancementClass.Trained)
            {
                var slope = isInstantPotion && Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM
                    ? CustomDMInstantPotionCookingSlope
                    : FoodCookingSlope;
                skillMod = Math.Max(1f + (((int)playerSkill.Current - 50) * slope), 1.0f);
                var difficulty = difficultyOverride ?? BoostValue;
                Proficiency.OnSuccessUse(player, playerSkill, difficulty);
            }

            return skillMod;
        }

        public void AddExtraRegen(Player player, CreatureVital vital)
        {
            var previousPoolValue = 0d;
            var newPoolvalue = 0d;
            var vitalString = "";
            var amount = 0d;

            switch (vital.Vital)
            {
                case PropertyAttribute2nd.MaxHealth:
                    amount = ExtraHealthRegenPool ?? 0;
                    break;
                case PropertyAttribute2nd.MaxStamina:
                    amount = ExtraStaminaRegenPool ?? 0;
                    break;
                case PropertyAttribute2nd.MaxMana:
                    amount = ExtraManaRegenPool ?? 0;
                    break;
            }

            if (amount > 0)
            {
                var difficulty = Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM && BoostValue <= 0 ? (int)Math.Round(amount) : (int?)null;
                var cookingMod = GetCookingMod(player, difficulty);
                amount *= cookingMod;
            }

            switch (vital.Vital)
            {
                case PropertyAttribute2nd.MaxHealth:
                    previousPoolValue = player.ExtraHealthRegenPool ?? 0;
                    newPoolvalue = Math.Clamp((player.ExtraHealthRegenPool ?? 0) + amount, 0, Creature.MaxRegenPoolValue);
                    player.ExtraHealthRegenPool = newPoolvalue;
                    vitalString = "Health";
                    break;
                case PropertyAttribute2nd.MaxStamina:
                    previousPoolValue = player.ExtraStaminaRegenPool ?? 0;
                    newPoolvalue = Math.Clamp((player.ExtraStaminaRegenPool ?? 0) + amount, 0, Creature.MaxRegenPoolValue);
                    player.ExtraStaminaRegenPool = newPoolvalue;
                    vitalString = "Stamina";
                    break;
                case PropertyAttribute2nd.MaxMana:
                    previousPoolValue = player.ExtraManaRegenPool ?? 0;
                    newPoolvalue = Math.Clamp((player.ExtraManaRegenPool ?? 0) + amount, 0, Creature.MaxRegenPoolValue);
                    player.ExtraManaRegenPool = newPoolvalue;
                    vitalString = "Mana";
                    break;
            }

            var changedAmount = newPoolvalue - previousPoolValue;
            var verb = "adds";
            var complement = "to";
            if (changedAmount < 0)
            {
                verb = "removes";
                complement = "from";
                changedAmount = Math.Abs(changedAmount);
            }

            var fullness = "";
            if(newPoolvalue >= Creature.MaxRegenPoolValue)
                fullness = $" You are completely full of {vitalString} food!";
            else if(newPoolvalue >= Creature.MaxRegenPoolValue * 0.75f)
                fullness = $" You are pretty full of {vitalString} food.";
            else if (newPoolvalue >= Creature.MaxRegenPoolValue * 0.5f)
                fullness = $" You are satiated of {vitalString} food.";
            else if (newPoolvalue >= Creature.MaxRegenPoolValue * 0.25f)
                fullness = $" You are still hungry for {vitalString} food.";
            else
                fullness = $" You are still very hungry for {vitalString} food!";

            player.Session.Network.EnqueueSend(new GameMessageSystemChat($"The {Name} {verb} {changedAmount:N0} points {complement} your {vitalString} extra regeneration pool.{fullness}", ChatMessageType.Broadcast));
            player.SendExtraRegenPool(vital);
        }

        public void BoostVital(Player player)
        {
            var vital = player.GetCreatureVital(BoosterEnum);

            if (vital == null)
            {
                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"{Name} ({Guid}) contains invalid vital {BoosterEnum}", ChatMessageType.Broadcast));
                return;
            }

            // only apply to restoration food?
            var ratingMod = BoostValue > 0 ? player.GetHealingRatingMod() : 1.0f;

            var boostValue = (int)Math.Round(BoostValue * ratingMod);

            if (boostValue > 0)
            {
                var cookingMod = GetCookingMod(player, isInstantPotion: true);
                boostValue = (int)(boostValue * cookingMod);
            }

            var vitalChange = (uint)Math.Abs(player.UpdateVitalDelta(vital, boostValue));

            if (BoosterEnum == PropertyAttribute2nd.Health)
            {
                if (BoostValue >= 0)
                    player.DamageHistory.OnHeal(vitalChange);
                else
                    player.DamageHistory.Add(this, DamageType.Health, vitalChange);
            }

            var pkLoweredMessage = "";
            //if (Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM && BoostValue >= 0 && player.PKTimerActive)
            //    pkLoweredMessage = " Your recent PvP activity lowers the effectiveness of this action.";

            var verb = BoostValue >= 0 ? "restores" : "takes";

            player.Session.Network.EnqueueSend(new GameMessageSystemChat($"The {Name} {verb} {vitalChange} points of your {BoosterEnum}.{pkLoweredMessage}", ChatMessageType.Broadcast));

            if (player.IsDead)
            {
                player.OnDeath(player.DamageHistory.LastDamager, DamageType.Health, false);
                player.Die();
            }
        }

        public void CastSpell(Player player)
        {
            var spell = new Spell(SpellDID.Value);

            if (spell.NotFound)
            {
                if (spell._spellBase != null)
                    player.Session.Network.EnqueueSend(new GameMessageSystemChat($"{spell.Name} spell not implemented, yet!", ChatMessageType.System));
                else
                    player.Session.Network.EnqueueSend(new GameMessageSystemChat($"Invalid spell id {SpellDID ?? 0}", ChatMessageType.System));

                return;
            }

            // should be 'You cast', instead of 'Item cast'
            // omitting the item caster here, so player is also used for enchantment registry caster,
            // which could prevent some scenarios with spamming enchantments from multiple food sources to protect against dispels
            player.TryCastSpell(spell, player, this, tryResist: false);
        }

        public Sound GetUseSound()
        {
            var useSound = UseSound;

            if (useSound == Sound.Invalid)
                useSound = Sound.Eat1;

            return useSound;
        }
    }
}
