using System;
using System.Numerics;

using ACE.Common;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Server.Entity;
using ACE.Server.Managers;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.Network.Structure;
using ACE.Server.Physics;
using ACE.Server.Physics.Common;
using ACE.Server.Physics.Extensions;

namespace ACE.Server.WorldObjects
{
    public enum SpellweaverState
    {
        Neutral,
        Weave,
        Repeat,
    }

    partial class Player
    {
        public const float RicochetRange = 6.0f;
        public const float RicochetDamagePenalty = 0.15f;
        public const float RicochetStaminaMod = 1.5f;

        public const double PinningShotArmedWindow = 10.0;
        public const float PinningShotStaminaMod = 1.5f;
        public const double PinningShotDuration = 5.0;
        public const float PinningShotSnareCooldown = 15.0f;

        public const float ManaShieldAbsorbFraction = 0.35f;
        public const float ManaShieldManaPerHp = 1.5f;

        public const double ArcaneGuardDuration = 10.0;
        public const float ArcaneGuardIncomingDamageMod = 0.60f;

        public const float RecklessDamageBonus = 0.25f;
        public const float RecklessIncomingDamageMod = 1.30f;
        public const float DefensiveIncomingDamageMod = 0.80f;

        public const double SpellweaverWindowSeconds = 10.0;
        public const float SpellweaverWeaveIntensityMod = 1.15f;
        public const float SpellweaverWeaveResistMod = 0.80f;
        public const float SpellweaverRepeatManaMod = 1.30f;
        public const float SpellweaverRepeatIntensityMod = 0.90f;

        public double PinningShotArmedUntil;
        public double ArcaneGuardUntil;

        public MagicSchool LastSpellweaverSchool = MagicSchool.None;
        public DamageType LastSpellweaverDamageType = DamageType.Undef;
        public double LastSpellweaverTime;

        public bool IsPinningShotArmed(double? now = null)
        {
            return PinningShotArmedUntil > (now ?? Time.GetUnixTime());
        }

        public bool PreparePinningShot(double? now = null)
        {
            if (GetEquippedMissileWeapon() == null)
            {
                Session?.Network.EnqueueSend(new GameMessageSystemChat("You must have a missile weapon equipped to use Pinning Shot.", ChatMessageType.Broadcast));
                return false;
            }

            PinningShotArmedUntil = (now ?? Time.GetUnixTime()) + PinningShotArmedWindow;
            Session?.Network.EnqueueSend(new GameMessageSystemChat("You ready a pinning shot.", ChatMessageType.CombatSelf));
            return true;
        }

        public bool ConsumePinningShot(double? now = null)
        {
            if (!IsPinningShotArmed(now))
                return false;

            PinningShotArmedUntil = 0;
            return true;
        }

        public void TryApplyPinningShot(Creature target, uint effectiveAttackSkill)
        {
            if (target == null || target.IsDead || target is Player)
                return;

            if (target.IsImmobile || target.IsSnared || target.SnareCooldown || target.EnchantmentManager.GetEnchantments(SpellCategory.Snare).Count > 0)
            {
                Session?.Network.EnqueueSend(new GameMessageSystemChat($"Your pinning shot cannot immobilize {target.Name} right now.", ChatMessageType.CombatSelf));
                return;
            }

            var defenseSkill = target.GetCreatureSkill(Skill.MissileDefense).Current;
            var chance = SkillCheck.GetSkillChance(effectiveAttackSkill, defenseSkill, SkillCheck.CustomDMPlayerAttackFactor);
            if (ThreadSafeRandom.Next(0.0f, 1.0f) >= chance)
            {
                Session?.Network.EnqueueSend(new GameMessageSystemChat($"{target.Name} resists your pinning shot!", ChatMessageType.CombatSelf));
                return;
            }

            var pinSpell = new Spell(SpellId.Ensnare) { OverrideDuration = PinningShotDuration };
            if (pinSpell.NotFound)
                return;

            var addResult = target.EnchantmentManager.Add(pinSpell, this, null, isWeaponSpell: true);
            if (addResult.Enchantment != null)
            {
                addResult.Enchantment.StatModValue = PinningShotSnareCooldown;
                target.Root();
                target.UpdateMoveSpeed();
                Creature.CustomDM_OnEnchantmentLanded(this, target, pinSpell);
                Session?.Network.EnqueueSend(new GameMessageSystemChat($"Your pinning shot immobilizes {target.Name}!", ChatMessageType.CombatSelf));
            }
        }

        public bool IsArcaneGuardActive(double? now = null)
        {
            return ArcaneGuardUntil > (now ?? Time.GetUnixTime());
        }

        public void RaiseArcaneGuard(double? now = null)
        {
            ArcaneGuardUntil = (now ?? Time.GetUnixTime()) + ArcaneGuardDuration;
            var cut = (int)Math.Round((1 - ArcaneGuardIncomingDamageMod) * 100);
            var message = CombatMode == CombatMode.Magic
                ? $"You raise an arcane guard: you take {cut}% less damage for {(int)ArcaneGuardDuration} seconds."
                : $"You raise an arcane guard, but it protects you only in magic combat mode ({(int)ArcaneGuardDuration} seconds).";
            Session?.Network.EnqueueSend(new GameMessageSystemChat(message, ChatMessageType.Magic));
        }

        /// <summary>
        /// Called right after health damage: a Reprieve leaves a player who would die in magic combat mode with a share of health,
        /// breaks, drains all mana and locks out the spell for a while
        /// </summary>
        public bool TryReprieve(bool notifyClient = true)
        {
            if (Health.Current > 0 || CombatMode != CombatMode.Magic || ConfigManager.Config.Server.WorldRuleset != Ruleset.CustomDM)
                return false;

            var ward = EnchantmentManager.GetReprieve();
            if (ward == null || ward.StatModKey <= 0)
                return false;

            UpdateVitalDelta(Health, Math.Max(1, (int)(Health.MaxValue * ward.StatModValue / 100)));
            UpdateVitalDelta(Mana, -(int)Mana.Current);

            // the spent ward stays as the lockout timer (SpellFlags.SpentLockout), shown in the spell window
            EnchantmentManager.Spend(ward, new Spell((uint)ward.SpellId).LockoutDuration);
            if (notifyClient)   // false in unit tests, which load no spell data for the update
                Session?.Network.EnqueueSend(new GameEventMagicUpdateEnchantment(Session, new Enchantment(this, ward)));

            EnqueueBroadcast(new GameMessageScript(Guid, PlayScript.HealthUpRed));
            Session?.Network.EnqueueSend(new GameMessageSystemChat($"Your Reprieve shatters, leaving you alive at {ward.StatModValue:0}% health and draining your mana.", ChatMessageType.Magic));

            return true;
        }

        public Creature FindRicochetTarget(Creature hitTarget)
        {
            if (hitTarget == null || PhysicsObj == null || hitTarget.PhysicsObj == null)
                return null;

            var visible = PhysicsObj.ObjMaint.GetVisibleObjectsValuesWhere(o => o.WeenieObj.WorldObject is Creature);
            visible.Sort(hitTarget.DistanceComparator);

            foreach (var obj in visible)
            {
                var creature = obj.WeenieObj.WorldObject as Creature;
                if (creature == null || creature == hitTarget || creature == this || creature.Teleporting || creature.IsDead)
                    continue;

                if (CheckPKStatusVsTarget(creature, null) != null)
                    continue;

                if (!creature.Attackable && creature.TargetingTactic == TargetingTactic.None)
                    continue;

                if (creature is CombatPet)
                    continue;

                if (Fellowship != null && creature is Player fellowPlayer && Fellowship.FellowshipMembers.ContainsKey(fellowPlayer.Guid.Full))
                    continue;

                if (hitTarget.GetCylinderDistance(creature) > RicochetRange)
                    continue;

                if (!hitTarget.IsDirectVisible(creature, 1))
                    continue;

                return creature;
            }

            return null;
        }

        public WorldObject TryRicochetProjectile(WorldObject sourceProjectile, Creature hitTarget)
        {
            if (sourceProjectile == null || hitTarget == null || CurrentLandblock == null || hitTarget.CurrentLandblock == null)
                return null;

            if (LandblockManager.CurrentlyTickingLandblockGroupsMultiThreaded && CurrentLandblock.CurrentLandblockGroup != hitTarget.CurrentLandblock.CurrentLandblockGroup)
                return null;

            var ricochetTarget = FindRicochetTarget(hitTarget);
            if (ricochetTarget?.PhysicsObj == null || hitTarget.PhysicsObj == null)
                return null;

            var ammo = sourceProjectile.ProjectileAmmo ?? sourceProjectile;
            var launcher = sourceProjectile.ProjectileLauncher;
            if (ammo == null)
                return null;

            var sourceLoc = hitTarget.PhysicsObj.Position.ACEPosition();
            var targetLoc = ricochetTarget.PhysicsObj.Position.ACEPosition();
            var crossLandblock = sourceLoc.Landblock != targetLoc.Landblock;

            var startPos = crossLandblock ? sourceLoc.ToGlobal(false) : sourceLoc.Pos;
            var endPos = crossLandblock ? targetLoc.ToGlobal(false) : targetLoc.Pos;

            startPos.Z += hitTarget.Height * 0.5f;
            endPos.Z += ricochetTarget.Height / GetAimHeight(ricochetTarget);

            var diff = endPos - startPos;
            if (diff.LengthSquared() < PhysicsGlobals.EPSILON)
                return null;

            var dir = Vector3.Normalize(diff);
            var horizontalDir = new Vector3(dir.X, dir.Y, 0.0f);
            var spawnOffset = hitTarget.PhysicsObj.GetPhysicsRadius() + 0.25f;
            var origin = sourceLoc.Pos;
            origin.Z += hitTarget.Height * 0.5f;
            origin += dir * spawnOffset;
            startPos += dir * spawnOffset;

            var yaw = horizontalDir.LengthSquared() > PhysicsGlobals.EPSILON ? (float)Math.Atan2(-horizontalDir.X, horizontalDir.Y) : 0.0f;
            var orientation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, yaw);

            var speed = GetProjectileSpeed();
            var velocity = GetProjectileVelocity(ricochetTarget, startPos, dir, endPos, speed, out _, useGravity: true);
            if (!velocity.IsValid() || velocity == Vector3.Zero)
                return null;

            return LaunchProjectile(launcher, ammo, ricochetTarget, origin, orientation, velocity, hitTarget, isRicochet: true);
        }

        public static (uint AbsorbedHp, int ManaCost) CalculateManaShieldAbsorption(float damage, uint currentMana)
        {
            if (damage <= 0.0f || currentMana == 0)
                return (0, 0);

            var desiredAbsorb = damage * ManaShieldAbsorbFraction;
            var maxAbsorb = currentMana / ManaShieldManaPerHp;
            var absorbedHp = (uint)Math.Min(Math.Round(desiredAbsorb), Math.Floor(maxAbsorb));
            if (absorbedHp == 0)
                return (0, 0);

            var manaCost = (int)Math.Ceiling(absorbedHp * ManaShieldManaPerHp);
            while (manaCost > currentMana && absorbedHp > 0)
            {
                absorbedHp--;
                manaCost = (int)Math.Ceiling(absorbedHp * ManaShieldManaPerHp);
            }

            return absorbedHp > 0 ? (absorbedHp, manaCost) : (0, 0);
        }

        public uint ApplyManaShield(ref float damage, WorldObject source, DamageType damageType)
        {
            if (ConfigManager.Config.Server.WorldRuleset != Ruleset.CustomDM)
                return 0;

            if (CombatMode != CombatMode.Magic || source == this || GetEquippedTechnique() != TacticAndTechniqueType.ManaShield)
                return 0;

            var (absorbedHp, manaCost) = CalculateManaShieldAbsorption(damage, Mana.Current);
            if (absorbedHp == 0)
                return 0;

            UpdateVitalDelta(Mana, -manaCost);
            damage = Math.Max(0.0f, damage - absorbedHp);

            if (Session != null && (source == null || SquelchManager == null || !SquelchManager.Squelches.Contains(source, ChatMessageType.Magic)))
            {
                var typeLabel = damageType != DamageType.Undef && damageType != DamageType.Health ? $"{damageType.GetName().ToLower()} " : "";
                Session.Network.EnqueueSend(new GameMessageSystemChat($"Your Mana Shield absorbs {absorbedHp:N0} points of {typeLabel}damage ({manaCost:N0} mana).", ChatMessageType.Magic));
            }

            return absorbedHp;
        }

        public float GetTechniqueIncomingDamageMod(WorldObject source)
        {
            if (ConfigManager.Config.Server.WorldRuleset != Ruleset.CustomDM || source == this)
                return 1.0f;

            var mod = GetEquippedTechnique() switch
            {
                TacticAndTechniqueType.Reckless => RecklessIncomingDamageMod,
                TacticAndTechniqueType.Defensive => DefensiveIncomingDamageMod,
                _ => 1.0f,
            };

            // the guard applies only while in magic combat mode, checked when the damage lands
            if (CombatMode == CombatMode.Magic && IsArcaneGuardActive())
                mod *= ArcaneGuardIncomingDamageMod;

            return mod;
        }

        public void ApplyTechniqueDamageReduction(ref float damage, WorldObject source, DamageType damageType)
        {
            damage *= GetTechniqueIncomingDamageMod(source);
            ApplyManaShield(ref damage, source, damageType);
        }

        public static SpellweaverState EvaluateSpellweaverTransition(MagicSchool lastSchool, DamageType lastDamageType, double lastTime, MagicSchool currentSchool, DamageType currentDamageType, double now)
        {
            if (lastSchool == MagicSchool.None || now - lastTime > SpellweaverWindowSeconds)
                return SpellweaverState.Neutral;

            if (currentSchool != lastSchool)
                return SpellweaverState.Weave;

            if (currentSchool == MagicSchool.WarMagic && currentDamageType != DamageType.Undef && lastDamageType != DamageType.Undef && currentDamageType != lastDamageType)
                return SpellweaverState.Weave;

            return SpellweaverState.Repeat;
        }

        public SpellweaverState EvaluateSpellweaver(Spell spell, double? now = null)
        {
            if (spell == null || spell.IsMetaspell || spell.IsCasterEffectProc || GetEquippedTechnique() != TacticAndTechniqueType.Spellweaver)
                return SpellweaverState.Neutral;

            return EvaluateSpellweaverTransition(LastSpellweaverSchool, LastSpellweaverDamageType, LastSpellweaverTime, spell.School, spell.DamageType, now ?? Time.GetUnixTime());
        }

        public void ApplyTechniqueSpellModifiers(Spell spell, double? now = null)
        {
            if (spell == null || spell.IsMetaspell || spell.IsCasterEffectProc)
                return;

            var technique = GetEquippedTechnique();

            if (technique == TacticAndTechniqueType.Spellweaver)
            {
                var currentTime = now ?? Time.GetUnixTime();
                var state = EvaluateSpellweaver(spell, currentTime);
                if (state == SpellweaverState.Weave)
                {
                    spell.IntensityMod *= SpellweaverWeaveIntensityMod;
                    spell.IsSpellweaverWeave = true;
                }
                else if (state == SpellweaverState.Repeat)
                    spell.IntensityMod *= SpellweaverRepeatIntensityMod;

                LastSpellweaverSchool = spell.School;
                LastSpellweaverDamageType = spell.DamageType;
                LastSpellweaverTime = currentTime;
            }
        }
    }
}
