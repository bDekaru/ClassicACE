using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.Factories.Tables;
using ACE.Server.WorldObjects;

namespace ACE.Server.CreatureGeneration
{
    /// <summary>
    /// How much a creature casts: a few of its attacks, most of them as war spells, or most of them with those that help its allies before the war spells
    /// </summary>
    public enum CasterKind { None, War, Support }

    /// <summary>
    /// The spell book of a generated creature (CustomDM): the roles and elements of its authored book, with the spells moved to the level
    /// of the curve and the chances set so that it casts a fixed share of its attacks
    /// </summary>
    public static class CreatureSpellBook
    {
        internal enum Role { Heal, HealOther, SelfBuff, OtherBuff, Debuff, Vulnerability, Drain, War }

        /// <summary>
        /// The spells a book keeps of each role. The ones with the highest authored chance stay
        /// </summary>
        private static readonly Dictionary<Role, int> MostSpells = new()
        {
            [Role.Heal] = 1, [Role.HealOther] = 1, [Role.SelfBuff] = 2, [Role.OtherBuff] = 2, [Role.Debuff] = 2, [Role.Vulnerability] = 1, [Role.Drain] = 1, [Role.War] = 4,
        };

        /// <summary>
        /// The share of its attacks that each role is cast in. The roles that a book lacks leave theirs to the others
        /// </summary>
        private static readonly Dictionary<Role, double> CasterShares = new() { [Role.Debuff] = 0.10, [Role.Drain] = 0.05, [Role.War] = 0.55 };

        private static readonly Dictionary<Role, double> SupporterShares = new() { [Role.Debuff] = 0.15, [Role.Vulnerability] = 0.10, [Role.Drain] = 0.05, [Role.War] = 0.40 };

        private static readonly Dictionary<Role, double> FighterShares = new() { [Role.Debuff] = 0.03, [Role.Drain] = 0.03, [Role.War] = 0.04 };

        /// <summary>
        /// The share of its attacks that a caster with a launcher casts, over all roles. It shoots the rest: the launcher has to be lowered for
        /// every cast, so more casts would leave it with fewer and harder hits
        /// </summary>
        internal const double LauncherCastShare = 0.30;

        /// <summary>
        /// The chance of each heal and buff. The AI casts them only when they are needed (a heal then has its own minimum chance), so they are
        /// rolled before the others and take little from them
        /// </summary>
        private const double SupportChance = 0.05;

        /// <summary>
        /// The chance of a support caster's spells on its allies, over all spells of the role, while an ally needs one
        /// </summary>
        private static readonly Dictionary<Role, double> SupporterChances = new() { [Role.HealOther] = 0.50, [Role.OtherBuff] = 0.25 };

        /// <summary>
        /// The creature level from which war spells are of level 1, 2 and so on, near the damage that the curve wants of a cast. The damage rating
        /// makes up the rest
        /// </summary>
        private static readonly int[] WarLevels = { 1, 13, 22, 30, 40, 55, 75 };

        /// <summary>
        /// Armor spells would make a creature on the curve, which has little armor, several times as tough against weapons and no tougher against war spells
        /// </summary>
        private static readonly HashSet<SpellCategory> LeftOut = new() { SpellCategory.ArmorLowering, SpellCategory.ArmorRaising };

        /// <summary>
        /// Vulnerabilities raise what the player takes from every other attack: only support casters have one
        /// </summary>
        private static readonly Dictionary<SpellCategory, DamageType> Vulnerabilities = new()
        {
            [SpellCategory.AcidVulnerability] = DamageType.Acid, [SpellCategory.BludgeonVulnerability] = DamageType.Bludgeon, [SpellCategory.ColdVulnerability] = DamageType.Cold,
            [SpellCategory.ElectricVulnerability] = DamageType.Electric, [SpellCategory.FireVulnerability] = DamageType.Fire, [SpellCategory.PierceVulnerability] = DamageType.Pierce,
            [SpellCategory.SlashVulnerability] = DamageType.Slash,
        };

        /// <summary>
        /// The seconds that a generated creature's vulnerability lasts, so that the player does not carry it into the next fights
        /// </summary>
        private const double VulnerabilityDuration = 30;

        private static readonly HashSet<SpellCategory> Protections = new()
        {
            SpellCategory.AcidProtection, SpellCategory.BludgeonProtection, SpellCategory.ColdProtection, SpellCategory.ElectricProtection,
            SpellCategory.FireProtection, SpellCategory.PierceProtection, SpellCategory.SlashProtection,
        };

        /// <summary>
        /// Protections and vulnerabilities change a share of the damage, so they don't have to grow with the creature: at this level a fifth less or a
        /// quarter more of one type
        /// </summary>
        private const int MaxShareLevel = 2;

        /// <summary>
        /// The share of a caster's casts that do damage: these make up for the debuffs, so that it is as dangerous as one with war spells only
        /// </summary>
        internal static double DamagingShare(IEnumerable<Spell> book)
        {
            var kept = book.ToLookup(RoleOf);
            var present = CasterShares.Where(s => kept.Contains(s.Key)).ToList();

            return present.Where(s => s.Key == Role.War || s.Key == Role.Drain && kept[s.Key].Any(TakesHealth)).Sum(s => s.Value) / present.Sum(s => s.Value);
        }

        private static bool TakesHealth(Spell spell) => spell.MetaSpellType == SpellType.Transfer ? spell.Source == PropertyAttribute2nd.Health : spell.VitalDamageType == DamageType.Health;

        /// <summary>
        /// The spells of a book that are cast only when they are needed, the heals and buffs
        /// </summary>
        internal static HashSet<int> SupportSpells(IEnumerable<Spell> book) =>
            book.Where(s => RoleOf(s) is Role.Heal or Role.HealOther or Role.SelfBuff or Role.OtherBuff).Select(s => (int)s.Id).ToHashSet();

        /// <summary>
        /// The share of a creature's attacks that it casts, without the support spells
        /// </summary>
        internal static double CastShare(IDictionary<int, float> book, ICollection<int> support) =>
            1 - book.Where(s => !support.Contains(s.Key)).Aggregate(1.0, (left, s) => left * (1 - (s.Value - 2.0)));

        /// <summary>
        /// A copy of the book that casts at most this share of the attacks, with the same proportions between the spells. The support spells, which
        /// come on top, are cast less by the same factor
        /// </summary>
        internal static Dictionary<int, float> LimitCastShare(IDictionary<int, float> book, ICollection<int> support, double share)
        {
            var scale = Math.Min(1, share / CastShare(book, support));
            var limited = new Dictionary<int, float>();
            var (left, newLeft) = (1.0, 1.0);

            foreach (var (id, value) in book)
            {
                if (support.Contains(id))
                {
                    limited[id] = (float)(2.0 + (value - 2.0) * scale);
                    continue;
                }

                var spellShare = left * (value - 2.0);
                limited[id] = (float)(2.0 + spellShare * scale / newLeft);
                left -= spellShare;
                newLeft -= spellShare * scale;
            }

            return limited;
        }

        /// <summary>
        /// The mana that a creature spends for each of its attacks, on average. It needs heals in about half of a fight
        /// </summary>
        internal static double ManaPerAttack(IDictionary<int, float> book)
        {
            var (mana, left) = (0.0, 1.0);

            foreach (var (id, value) in book)
            {
                var spell = new Spell(id);
                var share = left * (RoleOf(spell) is Role.Heal or Role.HealOther ? Math.Max(value - 2.0, Creature.HealNeededChance) / 2 : value - 2.0);
                mana += share * spell.BaseMana;
                left -= share;
            }

            return mana;
        }

        /// <summary>
        /// The book at the curve's level. Spells without levels (a quest creature's own) are left out, as nothing tells how strong they are
        /// </summary>
        public static Dictionary<int, float> Build(IDictionary<int, float> authored, CurveLevel row, CasterKind caster)
        {
            var warLevel = WarLevels.Count(from => row.Level >= from);
            var spells = new Dictionary<int, (Role Role, double Chance)>();

            foreach (var (id, chance) in authored)
            {
                var spell = new Spell(id);
                if (RoleOf(spell) is not { } role || (caster == CasterKind.Support ? role == Role.SelfBuff : role == Role.Vulnerability))
                    continue;

                // authored books have their debuffs, buffs and heals a level below their war spells
                var level = role is Role.War or Role.Drain ? warLevel : Math.Max(1, warLevel - 1);
                var leveled = AtLevel((SpellId)id, Protections.Contains(spell.Category) || role == Role.Vulnerability ? Math.Min(level, MaxShareLevel) : level);
                if (leveled == null)
                    continue;

                // two levels of a spell become one, with the chance of both
                var before = spells.GetValueOrDefault(leveled.Value).Chance;
                spells[leveled.Value] = (role, before + (chance > 2.0f ? chance - 2.0f : chance / 100.0f));
            }

            // the vulnerability is to the element it casts most
            var elements = Kept(spells, Role.War).Select(id => new Spell(id).DamageType).ToList();
            var vulnerabilities = spells.Where(s => s.Value.Role == Role.Vulnerability).Select(s => (Id: s.Key, Rank: elements.IndexOf(Vulnerabilities[new Spell(s.Key).Category]))).ToList();
            var own = vulnerabilities.Where(v => v.Rank >= 0).OrderBy(v => v.Rank).FirstOrDefault().Id;
            foreach (var (id, _) in vulnerabilities.Where(v => v.Id != own))
                spells.Remove(id);

            return Chances(spells, caster);
        }

        /// <summary>
        /// The spells of a role that a book keeps, the most cast ones first
        /// </summary>
        private static List<int> Kept(Dictionary<int, (Role Role, double Chance)> spells, Role role) =>
            spells.Where(s => s.Value.Role == role).OrderByDescending(s => s.Value.Chance).ThenBy(s => s.Key).Take(MostSpells[role]).Select(s => s.Key).ToList();

        /// <summary>
        /// Shortens a spell of a generated creature that lasts too long for one
        /// </summary>
        public static void LimitDuration(Spell spell)
        {
            if (Vulnerabilities.ContainsKey(spell.Category))
                spell.Duration = Math.Min(spell.Duration, VulnerabilityDuration);
        }

        /// <summary>
        /// The chances to write in the book. The AI rolls the spells in order until one succeeds, so a spell's chance counts what the earlier ones leave
        /// </summary>
        internal static Dictionary<int, float> Chances(Dictionary<int, (Role Role, double Chance)> spells, CasterKind caster)
        {
            var roles = spells.Select(s => s.Value.Role).Distinct().Order().ToDictionary(r => r, r => Kept(spells, r));
            var shares = caster switch { CasterKind.War => CasterShares, CasterKind.Support => SupporterShares, _ => FighterShares };

            // a support caster without war spells fights with its weapon the rest of the time
            var fill = caster == CasterKind.Support && !roles.ContainsKey(Role.War) ? 1 : shares.Values.Sum() / shares.Where(s => roles.ContainsKey(s.Key)).Sum(s => s.Value);

            var book = new Dictionary<int, float>();
            var left = 1.0;

            foreach (var (role, ids) in roles)
            {
                foreach (var id in ids)
                {
                    var chance = caster == CasterKind.Support && SupporterChances.TryGetValue(role, out var needed) ? needed / ids.Count : SupportChance;
                    if (shares.TryGetValue(role, out var share))
                    {
                        var spellShare = share * fill / ids.Count;
                        chance = spellShare / left;
                        left -= spellShare;
                    }

                    book[id] = (float)(2.0 + chance);
                }
            }

            return book;
        }

        /// <summary>
        /// The role of a spell, null for one that a generated creature can't have. A life projectile is one: its damage is a share of the
        /// caster's health, which the curve sets for the length of the fight
        /// </summary>
        private static Role? RoleOf(Spell spell)
        {
            if (spell.NotFound || spell.IsFellowshipSpell || LeftOut.Contains(spell.Category))
                return null;

            if (spell.IsBeneficial)
            {
                if (spell.MetaSpellType == SpellType.Boost && spell.VitalDamageType == DamageType.Health)
                    return spell.IsSelfTargeted ? Role.Heal : Role.HealOther;

                return spell.MetaSpellType != SpellType.Enchantment ? null : spell.IsSelfTargeted ? Role.SelfBuff : Role.OtherBuff;
            }

            if (spell.IsSelfTargeted)
                return null;

            return spell.MetaSpellType switch
            {
                SpellType.Projectile => Role.War,
                SpellType.Boost or SpellType.Transfer => Role.Drain,
                SpellType.Enchantment or SpellType.EnchantmentProjectile => Vulnerabilities.ContainsKey(spell.Category) ? Role.Vulnerability : Role.Debuff,
                _ => null,
            };
        }

        private static readonly Dictionary<DamageType, List<SpellId>> Bolts = new()
        {
            [DamageType.Slash] = SpellLevelProgression.WhirlingBlade, [DamageType.Pierce] = SpellLevelProgression.ForceBolt, [DamageType.Bludgeon] = SpellLevelProgression.ShockWave,
            [DamageType.Fire] = SpellLevelProgression.FlameBolt, [DamageType.Cold] = SpellLevelProgression.FrostBolt, [DamageType.Acid] = SpellLevelProgression.AcidStream,
            [DamageType.Electric] = SpellLevelProgression.LightningBolt,
        };

        /// <summary>
        /// The spell of the same kind at a level, or at the nearest one below that exists, or else the bolt of its element
        /// </summary>
        private static int? AtLevel(SpellId spell, int level)
        {
            var levels = SpellLevelProgression.GetSpellLevels(spell);
            if (levels == null)
                return null;

            var found = levels.Take(level).LastOrDefault(l => l != SpellId.Undef);
            if (found != SpellId.Undef)
                return (int)found;

            // volleys and blasts start at level 3
            return Bolts.TryGetValue(new Spell(spell).DamageType, out var bolts) ? (int)bolts[level - 1] : null;
        }

        /// <summary>
        /// What a war spell of a creature does on average before the target's resistance: half of a player's (SpellProjectile.CalculateDamage)
        /// </summary>
        private static double MeanDamage(Spell spell) => (spell.MinDamage + spell.MaxDamage) / 4.0;

        /// <summary>
        /// The mean damage of the book's war spells, 0 without any
        /// </summary>
        internal static double MeanWarDamage(IEnumerable<Spell> book) => book.Where(s => RoleOf(s) == Role.War).Select(MeanDamage).DefaultIfEmpty(0).Average();
    }
}
