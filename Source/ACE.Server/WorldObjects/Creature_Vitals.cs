using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using Microsoft.Extensions.Logging;

using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.WorldObjects.Entity;

namespace ACE.Server.WorldObjects
{
    partial class Creature
    {
        public readonly Dictionary<PropertyAttribute2nd, CreatureVital> Vitals = new Dictionary<PropertyAttribute2nd, CreatureVital>();

        public CreatureVital Health => Vitals[PropertyAttribute2nd.MaxHealth];
        public CreatureVital Stamina => Vitals[PropertyAttribute2nd.MaxStamina];
        public CreatureVital Mana => Vitals[PropertyAttribute2nd.MaxMana];

        public virtual void SetMaxVitals()
        {
            var missingHealth = Health.Missing;

            Health.Current = Health.MaxValue;
            Stamina.Current = Stamina.MaxValue;
            Mana.Current = Mana.MaxValue;

            DamageHistory.OnHeal(missingHealth);
        }

        public CreatureVital GetCreatureVital(PropertyAttribute2nd vital)
        {
            switch (vital)
            {
                case PropertyAttribute2nd.Health:
                    return Health;
                case PropertyAttribute2nd.Stamina:
                    return Stamina;
                case PropertyAttribute2nd.Mana:
                    return Mana;
                default:
                    log.LogError("{Name}.GetCreatureVital({Vital}): unexpected vital", Name, vital);
                    return null;
            }
        }

        /// <summary>
        /// Sets the current vital to a new value
        /// </summary>
        /// <returns>The actual change in the vital, after clamping between 0 and MaxVital</returns>
        public virtual int UpdateVital(CreatureVital vital, int newVal)
        {
            var before = vital.Current;
            vital.Current = (uint)Math.Clamp(newVal, 0, vital.MaxValue);
            return (int)(vital.Current - before);
        }

        public virtual int UpdateVital(CreatureVital vital, uint newVal)
        {
            return UpdateVital(vital, (int)newVal);
        }

        /// <summary>
        /// Updates a vital relative to current value
        /// </summary>
        public int UpdateVitalDelta(CreatureVital vital, int delta)
        {
            var newVital = (int)vital.Current + delta;

            return UpdateVital(vital, newVital);
        }

        public int UpdateVitalDelta(CreatureVital vital, uint delta)
        {
            return UpdateVitalDelta(vital, (int)delta);
        }

        /// <summary>
        /// Called every ~5 secs to regenerate vitals
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public virtual bool VitalHeartBeat()
        {
            if (IsDead)
                return false;

            var vitalUpdate = false;

            vitalUpdate |= VitalHeartBeat(Health);

            vitalUpdate |= VitalHeartBeat(Stamina);

            vitalUpdate |= VitalHeartBeat(Mana);

            return vitalUpdate;
        }

        public static double MaxRegenPoolValue = 1000d;
        public static double StartingRegenPoolValue = MaxRegenPoolValue * 0.625; // middle of the "Satiated" band of /hunger

        public double GetExtraRegen(CreatureVital vital)
        {
            var regenPool = 0d;
            var extraRegenAmount = 0d;
            switch (vital.Vital)
            {
                case PropertyAttribute2nd.MaxHealth:
                    regenPool = ExtraHealthRegenPool ?? 0;
                    extraRegenAmount = vital.MaxValue * 0.0035;
                    break;
                case PropertyAttribute2nd.MaxStamina:
                    regenPool = ExtraStaminaRegenPool ?? 0;
                    extraRegenAmount = vital.MaxValue * 0.004;
                    break;
                case PropertyAttribute2nd.MaxMana:
                    regenPool = ExtraManaRegenPool ?? 0;
                    extraRegenAmount = vital.MaxValue * 0.003;
                    break;
            }

            if (regenPool <= 0 || vital.Missing == 0)
                return 0d;

            var previousRegenPool = regenPool;
            if (regenPool > MaxRegenPoolValue)
                regenPool = MaxRegenPoolValue;

            var regenValue = Math.Min(extraRegenAmount, regenPool);
            regenValue = Math.Min(regenValue, vital.Missing);
            regenPool -= regenValue;

            switch (vital.Vital)
            {
                case PropertyAttribute2nd.MaxHealth:
                    ExtraHealthRegenPool = regenPool;
                    break;
                case PropertyAttribute2nd.MaxStamina:
                    ExtraStaminaRegenPool = regenPool;
                    break;
                case PropertyAttribute2nd.MaxMana:
                    ExtraManaRegenPool = regenPool;
                    break;
            }

            if (previousRegenPool != regenPool && this is Player player)
            {
                var vitalString = "";
                switch (vital.Vital)
                {
                    case PropertyAttribute2nd.MaxHealth:
                        vitalString = "Health";
                        break;
                    case PropertyAttribute2nd.MaxStamina:
                        vitalString = "Stamina";
                        break;
                    case PropertyAttribute2nd.MaxMana:
                        vitalString = "Mana";
                        break;
                }

                string fullness = null;
                if (regenPool == 0 && !(previousRegenPool == 0))
                    fullness = $"You have run out of {vitalString} food!";
                // The levels of /hunger: each one starts below its threshold, and the message names the level entered.
                else if (regenPool < MaxRegenPoolValue * 0.25f && !(previousRegenPool < MaxRegenPoolValue * 0.25f))
                    fullness = $"You are now very hungry for {vitalString} food!";
                else if (regenPool < MaxRegenPoolValue * 0.5f && !(previousRegenPool < MaxRegenPoolValue * 0.5f))
                    fullness = $"You are now hungry for {vitalString} food.";
                else if (regenPool < MaxRegenPoolValue * 0.75f && !(previousRegenPool < MaxRegenPoolValue * 0.75f))
                    fullness = $"You are now satiated of {vitalString} food.";

                if (fullness != null)
                    player.Session.Network.EnqueueSend(new GameMessageSystemChat(fullness, ChatMessageType.Broadcast));

                player.SendExtraRegenPool(vital);
            }

            return regenValue;
        }

        /// <summary>
        /// Updates a particular vital according to regeneration rate
        /// </summary>
        /// <param name="vital">The vital stat to update (health/stamina/mana)</param>
        /// <returns>TRUE if vital has changed</returns>
        public bool VitalHeartBeat(CreatureVital vital)
        {
            // Current and MaxValue are properties and include overhead in getting their values. We cache them so we only hit the overhead once.
            var vitalCurrent = vital.Current;
            var vitalMax = vital.MaxValue;

            if (vitalCurrent == vitalMax && vital.RegenRate > 0)
                return false;

            if (vitalCurrent > vitalMax)
            {
                UpdateVital(vital, vitalMax);
                return true;
            }

            if (vital.RegenRate == 0.0) return false;

            // take attributes into consideration (strength, endurance)
            var attributeMod = GetAttributeMod(vital);

            // take stance into consideration (combat, crouch, sitting, sleeping)
            var stanceMod = GetStanceMod(vital);

            // take enchantments into consideration:
            // (regeneration / rejuvenation / mana renewal / etc.)
            var enchantmentMod = EnchantmentManager.GetRegenerationMod(vital);

            var augMod = 1.0f;
            if (this is Player player && player.AugmentationFasterRegen > 0 && ForwardCommand == MotionCommand.Sleeping)
                augMod += player.AugmentationFasterRegen;

            // cap rate?
            var currentTick = vital.RegenRate * attributeMod * stanceMod * enchantmentMod * augMod;

            currentTick += GetExtraRegen(vital);

            // add in partially accumulated / rounded vitals from previous tick(s)
            var totalTick = currentTick + vital.PartialRegen;

            // accumulate partial vital rates between ticks
            var intTick = (int)totalTick;
            vital.PartialRegen = totalTick - intTick;

            if (intTick != 0)
            {
                //if (this is Player)
                //Console.WriteLine($"VitalTick({vital.Vital.ToSentence()}): attributeMod={attributeMod}, stanceMod={stanceMod}, enchantmentMod={enchantmentMod}, regenRate={vital.RegenRate}, currentTick={currentTick}, totalTick={totalTick}, accumulated={vital.PartialRegen}");

                UpdateVitalDelta(vital, intTick);
                if (vital.Vital == PropertyAttribute2nd.MaxHealth)
                {
                    if (intTick > 0)
                        DamageHistory.OnHeal((uint)intTick);
                    else
                    {
                        DamageHistory.Add(this, DamageType.Health, (uint)Math.Abs(intTick));

                        if (Health.Current <= 0)
                        {
                            OnDeath(DamageHistory.LastDamager, DamageType.Health);
                            Die();
                        }
                    }

                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Returns the vital regeneration modifier based on attributes
        /// (strength, endurance for health, stamina)
        /// </summary>
        public float GetAttributeMod(CreatureVital vital)
        {
            // only applies to players
            if (!(this is Player)) return 1.0f;

            // only applies for health?
            if (vital.Vital != PropertyAttribute2nd.MaxHealth) return 1.0f;

            // The combination of strength and endurance (with endurance being more important) allows one to regenerate hit points 
            // at a faster rate the higher one's endurance is. This bonus is in addition to any regeneration spells one may have placed upon themselves.
            // This regeneration bonus caps at around 110%.

            var strength = (int)Strength.Base;
            var endurance = (int)Endurance.Base;

            var strAndEnd = strength + (endurance * 2);

            //var modifier = 1.0 + (0.0494 * Math.Pow(strAndEnd, 1.179) / 100.0f);    // formula deduced from values present in the client pdb
            //var attributeMod = Math.Clamp(modifier, 1.0, 2.1);      // cap between + 0-110%

            if (strAndEnd <= 200)
                return 1.0f;

            var modifier = 1.0f + (float)(strAndEnd - 200) / 600;
            var attributeMod = Math.Clamp(modifier, 1.0f, 2.1f);

            return attributeMod;
        }

        private MotionCommand ForwardCommand => CurrentMovementData.MovementType == MovementType.Invalid && CurrentMovementData.Invalid != null ?
            CurrentMovementData.Invalid.State.ForwardCommand : MotionCommand.Invalid;

        /// <summary>
        /// Returns the vital regeneration modifier based on player stance
        /// (combat, crouch, sitting, sleeping)
        /// </summary>
        public float GetStanceMod(CreatureVital vital)
        {
            // only applies to players
            if ((this as Player) == null) return 1.0f;

            var forwardCommand = ForwardCommand;

            if (vital.Vital == PropertyAttribute2nd.MaxMana)
            {
                if (forwardCommand == MotionCommand.MeditateState && Common.ConfigManager.Config.Server.WorldRuleset == Common.Ruleset.CustomDM)
                    return 2.0f;
                else
                    return 1.0f;
            }

            // combat mode / running
            if (CombatMode != CombatMode.NonCombat || (forwardCommand == MotionCommand.RunForward && Common.ConfigManager.Config.Server.WorldRuleset != Common.Ruleset.CustomDM))
                return 0.5f;

            switch (forwardCommand)
            {
                // TODO: verify multipliers
                default:
                    return 1.0f;
                case MotionCommand.Crouch:
                    return 2.0f;
                case MotionCommand.Sitting:
                    return 2.5f;
                case MotionCommand.Sleeping:
                    return 3.0f;
            }
        }
    }
}
