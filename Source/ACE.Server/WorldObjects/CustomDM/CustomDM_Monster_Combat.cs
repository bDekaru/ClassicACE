
using ACE.Common;
using ACE.Entity.Enum;
using ACE.Server.Entity;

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
                    case 3: TrySwitchToMeleeAttack(); break;
                }
            }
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
