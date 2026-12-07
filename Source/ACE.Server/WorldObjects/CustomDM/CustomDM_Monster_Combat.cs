using System;

using Microsoft.Extensions.Logging;

using ACE.Common;
using ACE.Entity.Enum;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;

namespace ACE.Server.WorldObjects
{
    partial class Creature
    {
        private void CustomDM_MonsterProjectile_OnCollideEnvironment()
        {
            //Console.WriteLine($"{Name}.MonsterProjectile_OnCollideEnvironment()");
            MonsterProjectile_OnCollideEnvironment_Counter++;

            // chance of switching to melee, or static counter in retail?
            /*var rng = ThreadSafeRandom.Next(1, 3);
            if (rng == 3)
                SwitchToMeleeAttack();*/

            if (MonsterProjectile_OnCollideEnvironment_Counter >= 2 && ThreadSafeRandom.Next(1, 3) != 3)
            {
                MonsterProjectile_OnCollideEnvironment_Counter = 0;

                int maxRoll = HasMeleeWeapon ? 3 : 2;

                var currentUnixTime = Time.GetUnixTime();

                var roll = ThreadSafeRandom.Next(1, maxRoll);
                switch (roll)
                {
                    case 1:
                        if (LastWanderTime + MaxWanderFrequency < currentUnixTime && WanderChance > ThreadSafeRandom.Next(0.0f, 1.0f))
                            TryWandering(-45, 45, 4);
                        break;
                    case 2:
                        if (CanRoute && !LastRouteStartAttemptWasNullRoute)
                        {
                            if (LastWanderTime + MaxWanderFrequency < currentUnixTime && WanderChance > ThreadSafeRandom.Next(0.0f, 1.0f))
                                TryWandering(160, 200, 5);
                            TryRoute();
                        }
                        else
                            MissileCombatMeleeRangeMode = true;
                        break;
                    case 3: RequestWeaponSwitch(CombatType.Melee); break;
                }
            }
        }

        private void RequestWeaponSwitch(CombatType type)
        {
            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).RequestWeaponSwitch({type})");

            if (Activity == MonsterActivity.WeaponSwitch)
                return;

            RequestActivity(MonsterActivity.WeaponSwitch);
            WeaponSwitchType = type;
        }

        /// <summary>
        /// Puts the current weapon away and wields one of the other kind (WeaponSwitchType). The switch stays the creature's
        /// activity until the new weapon is in hand.
        /// </summary>
        private void CustomDM_SwitchWeapons()
        {
            if (!MoveReady())
                return;

            var toMelee = WeaponSwitchType == CombatType.Melee;

            // 24139 - Invisible Assailant never switches to melee?
            if (toMelee && (AiAllowedCombatStyle == CombatStyle.StubbornMissile || Visibility))
            {
                CustomDM_EndSwitchWeapons();
                return;
            }

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).SwitchWeapons({WeaponSwitchType})");

            CancelPendingMovement();

            BeginActivity(MonsterActivity.WeaponSwitch);
            SwitchWeaponsStartTime = Timers.RunningTime;

            if (IsDead || (toMelee ? !HasMeleeWeapon : !HasRangedWeapon))
            {
                CustomDM_EndSwitchWeapons();
                return;
            }

            CurrentAttackType = null;

            WorldObject weapon = toMelee ? GetEquippedMissileWeapon() : GetEquippedMeleeWeapon();
            WorldObject offHand = toMelee ? GetEquippedAmmo() : GetEquippedShield();

            if (toMelee && weapon == null && offHand == null)
            {
                CustomDM_EndSwitchWeapons();
                return;
            }

            var actionChain = new ActionChain();

            EnqueueMotion_Force(actionChain, MotionStance.NonCombat, MotionCommand.Ready, (MotionCommand)CurrentMotionState.Stance);

            EnqueueMotion_Force(actionChain, MotionStance.HandCombat, MotionCommand.Ready, MotionCommand.NonCombat);

            actionChain.AddAction(this, () =>
            {
                try
                {
                    if (IsDead)
                    {
                        CustomDM_EndSwitchWeapons();
                        return;
                    }

                    foreach (var item in new[] { weapon, offHand })
                    {
                        if (item == null)
                            continue;

                        TryUnwieldObjectWithBroadcasting(item.Guid, out _, out _);
                        if (!TryAddToInventory(item, 0, false, false))
                            item.Destroy();
                    }

                    EquipInventoryItems(true, toMelee, !toMelee, false);

                    var innerChain = new ActionChain();

                    EnqueueMotion_Force(innerChain, MotionStance.NonCombat, MotionCommand.Ready, (MotionCommand)CurrentMotionState.Stance);

                    innerChain.AddAction(this, () =>
                    {
                        if (IsDead)
                        {
                            CustomDM_EndSwitchWeapons();
                            return;
                        }

                        // inlined DoAttackStance() / slightly modified -- do not rely on SetCombatMode() for stance swapping time in 1 action,
                        // as it doesn't support that anymore
                        var newStanceTime = SetCombatMode(toMelee ? CombatMode.Melee : CombatMode.Missile);

                        NextMoveTime = NextAttackTime = Timers.RunningTime + newStanceTime;

                        PrevAttackTime = NextMoveTime - (AiUseMagicDelay ?? 3.0f);

                        PhysicsObj.StartTimer();

                        LastWeaponSwitchTime = Time.GetUnixTime();

                        // this is an unfortunate hack to fix the following scenario:
                        // since this function can be called at any point in time now,
                        // including when LaunchMissile -> EnqueueMotion is in the middle of an action queue,
                        // CurrentMotionState.Stance can get reset to the previous combat stance if that happens
                        var newStance = CurrentMotionState.Stance;

                        var swapChain = new ActionChain();
                        swapChain.AddDelaySeconds(2.0f);
                        swapChain.AddAction(this, () => CurrentMotionState.Stance = newStance);
                        swapChain.EnqueueChain();
                    });
                    innerChain.EnqueueChain();

                    TryRouteToTargetOutOfReach();

                    CustomDM_EndSwitchWeapons();
                }
                catch (Exception e)
                {
                    // the creature does nothing else while switching weapons, so an exception here would leave it waiting for the failsafe
                    log.LogError($"[CustomDM_Monster_Combat] 0x{Guid.Full:X8} {Name}: failed to switch weapons: {e}");

                    CustomDM_EndSwitchWeapons();
                }
            });
            actionChain.EnqueueChain();
        }

        private void CustomDM_EndSwitchWeapons()
        {
            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}).EndSwitchWeapons()");

            CancelPendingMovement();

            FinishActivity(MonsterActivity.WeaponSwitch);
            WeaponSwitchType = 0;
        }

        private bool CustomDM_TryRollSpell()
        {
            CurrentSpell = null;

            //Console.WriteLine($"{Name}.TryRollSpell(), probability={GetProbabilityAny()}");

            // monster spellbooks have probabilities with base 2.0
            // ie. a 5% chance would be 2.05 instead of 0.05

            // much less common, some monsters will have spells with just base 2.0 probability
            // there were probably other criteria used to select these spells (emote responses, monster ai responses)
            // for now, 2.0 base just becomes a 2% chance

            if (Biota.PropertiesSpellBook == null)
                return false;

            // We don't use thread safety here. Monster spell books aren't mutated cross-threads.
            // This reduces memory consumption by not cloning the spell book every single TryRollSpell()
            //foreach (var spell in Biota.CloneSpells(BiotaDatabaseLock)) // Thread-safe
            foreach (var spell in Biota.PropertiesSpellBook) // Not thread-safe
            {
                var probability = spell.Value > 2.0f ? spell.Value - 2.0f : spell.Value / 100.0f;

                var rng = ThreadSafeRandom.Next(0.0f, 1.0f);

                if (rng < probability)
                {
                    var spellToCast = new Spell(spell.Key);
                    if (!spellToCast.NotFound && (spellToCast.MetaSpellType == SpellType.Enchantment || spellToCast.MetaSpellType == SpellType.EnchantmentProjectile))
                    {
                        float durationLeft = 0;
                        if (spellToCast.IsSelfTargeted)
                            durationLeft = EnchantmentManager.GetEnchantmentDurationLeft(spellToCast.Id);
                        else if (AttackTarget != null)
                            durationLeft = AttackTarget.EnchantmentManager.GetEnchantmentDurationLeft(spellToCast.Id);

                        if (durationLeft > spellToCast.Duration / 3)
                            continue; // Do not reapply currently active enchantments unless they are almost expiring.
                    }
                    CurrentSpell = spellToCast;
                    return true;
                }
            }

            if (AiIncapableOfAnyMotion)
            {
                // Since we do not have any animations we need this to throttle our spell rolls.
                var powerupTime = (float)(PowerupTime ?? 1.0f);
                var postDelay = ThreadSafeRandom.Next(powerupTime * 0.5f, powerupTime * 1.5f);

                NextSpellCastTime = Timers.RunningTime + postDelay;
            }

            return false;
        }
    }
}
