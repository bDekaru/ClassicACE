using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

using Microsoft.Extensions.Logging;

using ACE.Common;
using ACE.Entity.Enum;
using ACE.Server.CreatureGeneration;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;
using ACE.Server.Physics;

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

                // a bow that keeps hitting a wall moves to a spot with a clear shot first
                if (CurrentAttackType == CombatType.Missile && TryMoveToFiringSpot(Time.GetUnixTime()))
                    return;

                int maxRoll = HasMeleeWeapon ? 3 : 2;

                var currentUnixTime = Time.GetUnixTime();

                var roll = ThreadSafeRandom.Next(1, maxRoll);
                switch (roll)
                {
                    case 1:
                        if (!IsImmobile && LastWanderTime + MaxWanderFrequency < currentUnixTime && WanderChance > ThreadSafeRandom.Next(0.0f, 1.0f))
                            TryWandering(-45, 45, 4);
                        break;
                    case 2:
                        if (!IsImmobile && CanRoute && !LastRouteStartAttemptWasNullRoute)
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

                    AddSwitchAction(innerChain, CustomDM_EndSwitchWeapons, () =>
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

                        CustomDM_EndSwitchWeapons();
                        TryRouteToTargetOutOfReach();
                    });
                    innerChain.EnqueueChain();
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

        /// <summary>
        /// The longest stretch of a missile's arc, in seconds of flight, that is checked as one straight line
        /// </summary>
        private const float ArcSegmentTime = 0.4f;

        /// <summary>
        /// How long, in seconds, an arc checked to a target is trusted
        /// </summary>
        private const double ClearShotCacheTime = 0.5;

        private uint ClearShotTargetId;
        private double ClearShotExpireTime;
        private bool ClearShot;

        /// <summary>
        /// True if a missile from this creature's bow or thrown weapon, wielded or in its pack, would get to the target. It flies
        /// in an arc, higher the slower the weapon, which can meet a ceiling that the line of sight passes under.
        /// </summary>
        private bool HasClearShot(WorldObject target, ACE.Entity.Position from = null)
        {
            var currentUnixTime = Time.GetUnixTime();
            if (from == null && target.Guid.Full == ClearShotTargetId && currentUnixTime < ClearShotExpireTime)
                return ClearShot;

            var weapon = GetEquippedMissileWeapon() ?? Inventory.Values.FirstOrDefault(i => i.WeenieType is WeenieType.MissileLauncher or WeenieType.Missile);
            if (weapon == null || PhysicsObj == null || target.PhysicsObj == null)
                return false;

            var isThrown = weapon.WeenieType == WeenieType.Missile;
            var ammo = isThrown ? weapon : GetEquippedAmmo() ?? Inventory.Values.FirstOrDefault(i => i.WeenieType == WeenieType.Ammunition);
            if (ammo == null)
                return false;

            var pos = from != null ? new Physics.Common.Position(from) : new Physics.Common.Position(PhysicsObj.Position);
            var targetPos = new Physics.Common.Position(target.PhysicsObj.Position);

            if (Physics.PhysicsObj.GetBlockDist(pos, targetPos) > 1)
                return false;

            var toTarget = pos.GetOffset(targetPos);
            pos.Frame.Origin.Z += Height * ProjSpawnHeight;
            targetPos.Frame.Origin.Z += target.Height / GetAimHeight(target);

            // not GetProjectileSpeed, which only knows a wielded weapon
            var speed = isThrown ? GetThrownWeaponMaxVelocity((int)Strength.Current, weapon.StackUnitEncumbrance ?? weapon.EncumbranceVal ?? 1) : weapon.MaximumVelocity ?? DefaultProjectileSpeed;
            if (speed <= 0)
                speed = DefaultProjectileSpeed;

            speed = Math.Min(speed, PhysicsGlobals.MaxVelocity);

            var gravity = -PhysicsGlobals.Gravity;
            if (Trajectory.solve_ballistic_arc(Vector3.Zero, (float)speed, pos.GetOffset(targetPos), gravity, out var aimVelocity, out _, out _, out _) == 0)
                return false;

            // a shot starts in front of the creature, higher or lower with the aim
            var heading = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.Atan2(-toTarget.X, toTarget.Y));
            var spawnOffset = Vector3.Transform(GetProjectileSpawnOrigin(ammo.WeenieClassId, GetAimLevel(aimVelocity)), heading);
            spawnOffset.Z -= Height * ProjSpawnHeight;

            var spawnPos = new Physics.Common.Position(pos);
            spawnPos.Frame.Origin += spawnOffset;
            if (Trajectory.solve_ballistic_arc(Vector3.Zero, (float)speed, spawnPos.GetOffset(targetPos), gravity, out var velocity, out _, out var flightTime, out _) == 0)
                return false;

            // the way out to the spawn point, then the arc: one stretch ends at its top, where a ceiling is met first
            var topTime = Math.Clamp(velocity.Z / gravity, 0, flightTime);
            var points = new List<Vector3> { spawnOffset };
            foreach (var (start, end) in new[] { (0f, topTime), (topTime, flightTime) })
            {
                var count = (int)MathF.Ceiling((end - start) / ArcSegmentTime);
                for (var i = 1; i <= count; i++)
                {
                    var time = start + (end - start) * i / count;
                    points.Add(spawnOffset + velocity * time - new Vector3(0, 0, 0.5f * gravity * time * time));
                }
            }

            // solid like the real projectile: an ethereal one passes through object props that stop a shot
            var sightObj = Physics.PhysicsObj.makeObject(ammo.SetupTableId, 0, false, true);
            sightObj.State |= PhysicsState.Missile;
            sightObj.ProjectileTarget = target.PhysicsObj;
            sightObj.CurCell = from != null ? Physics.Common.LScape.get_landcell(from.Cell) : PhysicsObj.CurCell;
            sightObj.Scale = ammo.ObjScale ?? 1.0f;

            var clear = true;
            var travelled = Vector3.Zero;

            foreach (var point in points)
            {
                var next = new Physics.Common.Position(pos);
                next.Frame.Origin += point - travelled;
                travelled = point;

                var transition = sightObj.transition(pos, next, false);
                if (transition == null)
                {
                    clear = false;
                    break;
                }

                var hit = transition.CollisionInfo.CollideObject.Any(c => c.ID == target.PhysicsObj.ID);
                var stopped = transition.SpherePath.CurPos.Distance(next) >= 0.1f; // the flight stops at what blocks it
                pos = new Physics.Common.Position(transition.SpherePath.CurPos);
                sightObj.CurCell = transition.SpherePath.CurCell;
                Physics.Animation.Transition.Release(transition);

                if (hit || stopped)
                {
                    clear = hit;
                    break;
                }
            }

            sightObj.DestroyObject();

            // the cache is for the shot from where the creature stands
            if (from != null)
                return clear;

            ClearShotTargetId = target.Guid.Full;
            ClearShotExpireTime = currentUnixTime + ClearShotCacheTime;
            return ClearShot = clear;
        }

        private bool CustomDM_TryRollSpell()
        {
            CurrentSpell = null;
            SpellAllyTarget = null;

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

                var isHeal = HealSpells.TryGetValue(spell.Key, out var healsSelf);
                var isBuffOther = BuffOtherSpells.Contains(spell.Key);
                if (isHeal)
                    probability = Math.Max(probability, HealNeededChance);

                var rng = ThreadSafeRandom.Next(0.0f, 1.0f);

                if (rng < probability)
                {
                    var spellToCast = new Spell(spell.Key);
                    if (IsProcedural && !spellToCast.NotFound)
                        CreatureSpellBook.LimitDuration(spellToCast);

                    // without the mana for it the attack would be lost
                    if (!spellToCast.NotFound && AiUsesMana && CalculateManaUsage(this, spellToCast, spellToCast.IsSelfTargeted ? this : AttackTarget) > Mana.Current)
                        continue;

                    // a heal or a buff on an ally only when one is needed, and a projectile only with a line to the target
                    if (!spellToCast.NotFound && (isHeal && !NeedsHeal(spellToCast, healsSelf) || isBuffOther && !NeedsBuffOther(spellToCast) || spellToCast.IsProjectile && AttackTarget != null && !IsDirectVisible(AttackTarget)))
                        continue;

                    if (!spellToCast.NotFound && !isBuffOther && (spellToCast.MetaSpellType == SpellType.Enchantment || spellToCast.MetaSpellType == SpellType.EnchantmentProjectile))
                    {
                        float durationLeft = 0;
                        if (spellToCast.IsSelfTargeted)
                        {
                            if (HasBuff(spellToCast))
                                continue;
                        }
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
