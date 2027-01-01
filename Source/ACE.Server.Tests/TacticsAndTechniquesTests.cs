using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Common;
using ACE.DatLoader;
using ACE.DatLoader.Entity;
using ACE.DatLoader.FileTypes;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Network;
using ACE.Server.Network.Sequence;
using ACE.Server.WorldObjects;
using ACE.Server.WorldObjects.Entity;
using ACE.Server.WorldObjects.Managers;

namespace ACE.Server.Tests
{
    [TestClass]
    public class TacticsAndTechniquesTests
    {
        private static MasterConfiguration prevConfig;
        private static PortalDatDatabase prevPortalDat;

        private static readonly FieldInfo PortalDatBackingField = typeof(DatManager).GetField("<PortalDat>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo SecondaryAttrTableField = typeof(PortalDatDatabase).GetField("<SecondaryAttributeTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SpellTableField = typeof(PortalDatDatabase).GetField("<SpellTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo BiotaBackingField = typeof(WorldObject).GetField("<Biota>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo BiotaLockField = typeof(WorldObject).GetField("BiotaDatabaseLock", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo AttributesBackingField = typeof(Creature).GetField("Attributes", BindingFlags.Instance | BindingFlags.Public);
        private static readonly FieldInfo VitalsBackingField = typeof(Creature).GetField("Vitals", BindingFlags.Instance | BindingFlags.Public);
        private static readonly FieldInfo EquippedObjectsField = typeof(Creature).GetField("<EquippedObjects>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly PropertyInfo CombatModeProp = typeof(Creature).GetProperty("CombatMode", BindingFlags.Instance | BindingFlags.Public);
        private static readonly FieldInfo GuidBackingField = typeof(WorldObject).GetField("<Guid>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SequencesBackingField = typeof(WorldObject).GetField("<Sequences>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SessionBackingField = typeof(Player).GetField("<Session>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo NetworkBackingField = typeof(Session).GetField("<Network>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo IsReleasedField = typeof(NetworkSession).GetField("isReleased", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SpellBaseField = typeof(Spell).GetField("_spellBase", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo SpellRowField = typeof(Spell).GetField("_spell", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        [ClassInitialize]
        public static void ClassInitialize(TestContext context)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

            prevConfig = ConfigManager.Config;
            var config = new MasterConfiguration();
            config.Server.WorldRuleset = Ruleset.CustomDM;
            ConfigManager.Initialize(config);

            prevPortalDat = DatManager.PortalDat;
            var stubPortalDat = (PortalDatDatabase)RuntimeHelpers.GetUninitializedObject(typeof(PortalDatDatabase));
            SecondaryAttrTableField.SetValue(stubPortalDat, new SecondaryAttributeTable());
            SpellTableField.SetValue(stubPortalDat, new SpellTable());
            PortalDatBackingField.SetValue(null, stubPortalDat);
        }

        [ClassCleanup]
        public static void ClassCleanup()
        {
            PortalDatBackingField.SetValue(null, prevPortalDat);

            if (prevConfig != null)
                ConfigManager.Initialize(prevConfig);
        }

        private static Player CreateStubPlayer(uint maxMana = 400, uint curMana = 400, CombatMode combatMode = CombatMode.Magic, TacticAndTechniqueType technique = TacticAndTechniqueType.None)
        {
            var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
            var biota = new Biota
            {
                PropertiesFloat = new Dictionary<PropertyFloat, double>(),
                PropertiesInt = new Dictionary<PropertyInt, int>(),
                PropertiesAttribute = new Dictionary<PropertyAttribute, PropertiesAttribute>
                {
                    [PropertyAttribute.Endurance] = new PropertiesAttribute { InitLevel = 100 },
                    [PropertyAttribute.Self] = new PropertiesAttribute { InitLevel = 100 },
                },
                PropertiesAttribute2nd = new Dictionary<PropertyAttribute2nd, PropertiesAttribute2nd>
                {
                    [PropertyAttribute2nd.MaxHealth] = new PropertiesAttribute2nd { InitLevel = 300, CurrentLevel = 300 },
                    [PropertyAttribute2nd.MaxStamina] = new PropertiesAttribute2nd { InitLevel = 300, CurrentLevel = 300 },
                    [PropertyAttribute2nd.MaxMana] = new PropertiesAttribute2nd { InitLevel = maxMana, CurrentLevel = curMana },
                },
                PropertiesEnchantmentRegistry = new Collection<PropertiesEnchantmentRegistry>(),
            };

            BiotaBackingField.SetValue(player, biota);
            BiotaLockField.SetValue(player, new ReaderWriterLockSlim());
            SequencesBackingField.SetValue(player, new SequenceManager());
            var session = (Session)RuntimeHelpers.GetUninitializedObject(typeof(Session));
            var netSession = (NetworkSession)RuntimeHelpers.GetUninitializedObject(typeof(NetworkSession));
            IsReleasedField.SetValue(netSession, true);
            NetworkBackingField.SetValue(session, netSession);
            SessionBackingField.SetValue(player, session);
            player.EnchantmentManager = new EnchantmentManagerWithCaching(player);
            CombatModeProp.SetValue(player, combatMode);

            var attrs = new Dictionary<PropertyAttribute, CreatureAttribute>
            {
                [PropertyAttribute.Endurance] = new CreatureAttribute(player, PropertyAttribute.Endurance),
                [PropertyAttribute.Self] = new CreatureAttribute(player, PropertyAttribute.Self),
            };
            AttributesBackingField.SetValue(player, attrs);

            var vitals = new Dictionary<PropertyAttribute2nd, CreatureVital>
            {
                [PropertyAttribute2nd.MaxHealth] = new CreatureVital(player, PropertyAttribute2nd.MaxHealth),
                [PropertyAttribute2nd.MaxStamina] = new CreatureVital(player, PropertyAttribute2nd.MaxStamina),
                [PropertyAttribute2nd.MaxMana] = new CreatureVital(player, PropertyAttribute2nd.MaxMana),
            };
            VitalsBackingField.SetValue(player, vitals);
            player.Mana.Current = curMana;

            var equipped = new Dictionary<ObjectGuid, WorldObject>();
            if (technique != TacticAndTechniqueType.None)
            {
                var trinket = (GenericObject)RuntimeHelpers.GetUninitializedObject(typeof(GenericObject));
                var trinketBiota = new Biota
                {
                    PropertiesInt = new Dictionary<PropertyInt, int>
                    {
                        [PropertyInt.CurrentWieldedLocation] = (int)EquipMask.TrinketOne,
                        [PropertyInt.TacticAndTechniqueId] = (int)technique,
                    },
                };
                BiotaBackingField.SetValue(trinket, trinketBiota);
                BiotaLockField.SetValue(trinket, new ReaderWriterLockSlim());
                var trinketGuid = new ObjectGuid(0x80000001);
                GuidBackingField.SetValue(trinket, trinketGuid);
                equipped[trinketGuid] = trinket;
            }
            EquippedObjectsField.SetValue(player, equipped);

            return player;
        }

        private static Spell CreateStubSpell(MagicSchool school, DamageType damageType = DamageType.Undef, bool isMetaspell = false)
        {
            var spell = (Spell)RuntimeHelpers.GetUninitializedObject(typeof(Spell));
            var spellBase = new SpellBase
            {
                School = school,
                Category = isMetaspell ? SpellCategory.EmpowerSpell : SpellCategory.Undef,
                MetaSpellType = SpellType.Projectile,
            };
            var spellRow = new ACE.Database.Models.World.Spell
            {
                EType = (uint)damageType,
            };
            SpellBaseField.SetValue(spell, spellBase);
            SpellRowField.SetValue(spell, spellRow);
            spell.IntensityMod = 1.0f;
            return spell;
        }

        [TestMethod]
        public void EnumValuesMatchDatabaseIds()
        {
            Assert.AreEqual(10, (int)TacticAndTechniqueType.Ricochet);
            Assert.AreEqual(11, (int)TacticAndTechniqueType.PinningShot);
            Assert.AreEqual(12, (int)TacticAndTechniqueType.ManaShield);
            Assert.AreEqual(13, (int)TacticAndTechniqueType.Spellweaver);
            Assert.AreEqual(14, (int)TacticAndTechniqueType.ArcaneGuard);
        }

        [TestMethod]
        public void ArcaneGuardCutsDamageOnlyInMagicModeWhileActive()
        {
            var attacker = (Creature)RuntimeHelpers.GetUninitializedObject(typeof(Creature));
            var caster = CreateStubPlayer(400, 200, CombatMode.Magic, TacticAndTechniqueType.None);
            var melee = CreateStubPlayer(400, 200, CombatMode.Melee, TacticAndTechniqueType.None);

            Assert.AreEqual(1.0f, caster.GetTechniqueIncomingDamageMod(attacker), 0.0001f);

            var now = Time.GetUnixTime();
            caster.ArcaneGuardUntil = now + Player.ArcaneGuardDuration;
            melee.ArcaneGuardUntil = now + Player.ArcaneGuardDuration;

            Assert.AreEqual(Player.ArcaneGuardIncomingDamageMod, caster.GetTechniqueIncomingDamageMod(attacker), 0.0001f);
            Assert.AreEqual(1.0f, melee.GetTechniqueIncomingDamageMod(attacker), 0.0001f);

            caster.ArcaneGuardUntil = now - 1.0;
            Assert.AreEqual(1.0f, caster.GetTechniqueIncomingDamageMod(attacker), 0.0001f);
        }

        private static PropertiesEnchantmentRegistry AddReprieve(Player player, float healthLeftPercent)
        {
            var ward = new PropertiesEnchantmentRegistry
            {
                SpellId = (int)SpellId.Reprieve7,
                SpellCategory = SpellCategory.Reprieve,
                PowerLevel = 300,
                StatModKey = 1,
                StatModValue = healthLeftPercent,
                Duration = 900,
                LayerId = 1,
            };
            ((Biota)BiotaBackingField.GetValue(player)).PropertiesEnchantmentRegistry.Add(ward);
            return ward;
        }

        [TestMethod]
        public void ReprieveSavesFromDeathOnceInMagicMode()
        {
            var caster = CreateStubPlayer(400, 300, CombatMode.Magic);
            var melee = CreateStubPlayer(400, 300, CombatMode.Melee);
            AddReprieve(caster, 25);
            AddReprieve(melee, 25);

            caster.Health.Current = 0;
            melee.Health.Current = 0;
            Assert.IsFalse(melee.TryReprieve());
            Assert.IsNotNull(melee.EnchantmentManager.GetReprieve());

            Assert.IsTrue(caster.TryReprieve(false));
            Assert.AreEqual(75u, caster.Health.Current);
            Assert.AreEqual(0u, caster.Mana.Current);

            // the spent ward stays as the lockout timer and cannot save again
            var spent = caster.EnchantmentManager.GetReprieve();
            Assert.AreEqual(0u, spent.StatModKey);
            Assert.AreEqual(0.0, spent.StartTime, 0.001);   // timer restarted; its length comes from the spell data, which tests do not load

            caster.Health.Current = 0;
            Assert.IsFalse(caster.TryReprieve());
        }

        [TestMethod]
        public void ManaShieldAbsorptionFormulaAndManaCap()
        {
            var (absorbed, manaCost) = Player.CalculateManaShieldAbsorption(100f, 200);
            Assert.AreEqual(35u, absorbed);
            Assert.AreEqual(53, manaCost);

            // Low mana caps absorption to what current mana can pay at 1.5 mana/HP
            var (cappedAbsorb, cappedMana) = Player.CalculateManaShieldAbsorption(100f, 30);
            Assert.AreEqual(20u, cappedAbsorb);
            Assert.AreEqual(30, cappedMana);

            Assert.AreEqual((0u, 0), Player.CalculateManaShieldAbsorption(0f, 200));
            Assert.AreEqual((0u, 0), Player.CalculateManaShieldAbsorption(100f, 0));
        }

        [TestMethod]
        public void ManaShieldGatedToMagicModeAndExternalDamage()
        {
            var attacker = (Creature)RuntimeHelpers.GetUninitializedObject(typeof(Creature));

            var meleePlayer = CreateStubPlayer(400, 200, CombatMode.Melee, TacticAndTechniqueType.ManaShield);
            float meleeDmg = 100f;
            Assert.AreEqual(0u, meleePlayer.ApplyManaShield(ref meleeDmg, attacker, DamageType.Slash));
            Assert.AreEqual(100f, meleeDmg);
            Assert.AreEqual(200u, meleePlayer.Mana.Current);

            var magicPlayer = CreateStubPlayer(400, 200, CombatMode.Magic, TacticAndTechniqueType.ManaShield);
            float selfDmg = 100f;
            Assert.AreEqual(0u, magicPlayer.ApplyManaShield(ref selfDmg, magicPlayer, DamageType.Fire));
            Assert.AreEqual(100f, selfDmg);

            float incomingDmg = 100f;
            Assert.AreEqual(35u, magicPlayer.ApplyManaShield(ref incomingDmg, attacker, DamageType.Slash));
            Assert.AreEqual(65f, incomingDmg);
            Assert.AreEqual(147u, magicPlayer.Mana.Current);

            // Mana Shield has no spell intensity penalty (extra mana drain is its downside)
            var spell = CreateStubSpell(MagicSchool.WarMagic, DamageType.Fire);
            magicPlayer.ApplyTechniqueSpellModifiers(spell, 100.0);
            Assert.AreEqual(1.0f, spell.IntensityMod, 0.0001f);

            var meleeSpell = CreateStubSpell(MagicSchool.WarMagic, DamageType.Fire);
            meleePlayer.ApplyTechniqueSpellModifiers(meleeSpell, 100.0);
            Assert.AreEqual(1.0f, meleeSpell.IntensityMod, 0.0001f);
        }

        [TestMethod]
        public void TechniqueIncomingDamageAndPowerShotAccuracy()
        {
            var attacker = (Creature)RuntimeHelpers.GetUninitializedObject(typeof(Creature));
            var reckless = CreateStubPlayer(400, 200, CombatMode.Melee, TacticAndTechniqueType.Reckless);
            Assert.AreEqual(Player.RecklessIncomingDamageMod, reckless.GetTechniqueIncomingDamageMod(attacker), 0.0001f);
            Assert.AreEqual(1.0f, reckless.GetTechniqueIncomingDamageMod(reckless), 0.0001f);

            var defensive = CreateStubPlayer(400, 200, CombatMode.Melee, TacticAndTechniqueType.Defensive);
            Assert.AreEqual(Player.DefensiveIncomingDamageMod, defensive.GetTechniqueIncomingDamageMod(attacker), 0.0001f);
            Assert.AreEqual(1.0f, defensive.GetTechniqueIncomingDamageMod(defensive), 0.0001f);

            var normal = CreateStubPlayer(400, 200, CombatMode.Melee, TacticAndTechniqueType.None);
            Assert.AreEqual(1.0f, normal.GetTechniqueIncomingDamageMod(attacker), 0.0001f);

            var archer = CreateStubPlayer(400, 200, CombatMode.Missile, TacticAndTechniqueType.PowerShot);
            var bow = (MissileLauncher)RuntimeHelpers.GetUninitializedObject(typeof(MissileLauncher));
            var bowBiota = new Biota
            {
                WeenieType = WeenieType.MissileLauncher,
                PropertiesInt = new Dictionary<PropertyInt, int>
                {
                    [PropertyInt.CurrentWieldedLocation] = (int)EquipMask.MissileWeapon,
                    [PropertyInt.ItemType] = (int)ItemType.MissileWeapon,
                    [PropertyInt.DefaultCombatStyle] = (int)CombatStyle.Bow,
                },
            };
            BiotaBackingField.SetValue(bow, bowBiota);
            BiotaLockField.SetValue(bow, new ReaderWriterLockSlim());
            Assert.IsTrue(bow.IsRanged);
            archer.AccuracyLevel = 0.5f;
            Assert.AreEqual(0.935f, archer.GetAccuracyMod(bow), 0.0001f);
            archer.AccuracyLevel = 1.0f;
            Assert.AreEqual(1.275f, archer.GetAccuracyMod(bow), 0.0001f);

            var plainArcher = CreateStubPlayer(400, 200, CombatMode.Missile, TacticAndTechniqueType.None);
            plainArcher.AccuracyLevel = 0.5f;
            Assert.AreEqual(1.1f, plainArcher.GetAccuracyMod(bow), 0.0001f);
            plainArcher.AccuracyLevel = 1.0f;
            Assert.AreEqual(1.5f, plainArcher.GetAccuracyMod(bow), 0.0001f);
        }

        [TestMethod]
        public void SpellweaverAlternatesSchoolsAndWarElements()
        {
            // First cast or expired window is neutral
            Assert.AreEqual(SpellweaverState.Neutral, Player.EvaluateSpellweaverTransition(MagicSchool.None, DamageType.Undef, 0, MagicSchool.WarMagic, DamageType.Fire, 100));
            Assert.AreEqual(SpellweaverState.Neutral, Player.EvaluateSpellweaverTransition(MagicSchool.WarMagic, DamageType.Fire, 100, MagicSchool.WarMagic, DamageType.Fire, 111));

            // Alternating War elements weaves; same element repeats
            Assert.AreEqual(SpellweaverState.Weave, Player.EvaluateSpellweaverTransition(MagicSchool.WarMagic, DamageType.Fire, 100, MagicSchool.WarMagic, DamageType.Cold, 105));
            Assert.AreEqual(SpellweaverState.Repeat, Player.EvaluateSpellweaverTransition(MagicSchool.WarMagic, DamageType.Fire, 100, MagicSchool.WarMagic, DamageType.Fire, 105));

            // Alternating Magic Schools weaves; same non-War school repeats
            Assert.AreEqual(SpellweaverState.Weave, Player.EvaluateSpellweaverTransition(MagicSchool.CreatureEnchantment, DamageType.Undef, 100, MagicSchool.WarMagic, DamageType.Fire, 105));
            Assert.AreEqual(SpellweaverState.Weave, Player.EvaluateSpellweaverTransition(MagicSchool.WarMagic, DamageType.Fire, 100, MagicSchool.LifeMagic, DamageType.Undef, 105));
            Assert.AreEqual(SpellweaverState.Repeat, Player.EvaluateSpellweaverTransition(MagicSchool.LifeMagic, DamageType.Undef, 100, MagicSchool.LifeMagic, DamageType.Undef, 105));
        }

        [TestMethod]
        public void SpellweaverModifiersAndCopyMetaspells()
        {
            var player = CreateStubPlayer(400, 400, CombatMode.Magic, TacticAndTechniqueType.Spellweaver);

            var first = CreateStubSpell(MagicSchool.WarMagic, DamageType.Fire);
            player.ApplyTechniqueSpellModifiers(first, 100.0);
            Assert.AreEqual(1.0f, first.IntensityMod, 0.0001f);
            Assert.IsFalse(first.IsSpellweaverWeave);

            var woven = CreateStubSpell(MagicSchool.WarMagic, DamageType.Cold);
            player.ApplyTechniqueSpellModifiers(woven, 103.0);
            Assert.AreEqual(Player.SpellweaverWeaveIntensityMod, woven.IntensityMod, 0.0001f);
            Assert.IsTrue(woven.IsSpellweaverWeave);

            var copy = CreateStubSpell(MagicSchool.WarMagic, DamageType.Cold);
            copy.CopyMetaspellsFrom(woven);
            Assert.IsTrue(copy.IsSpellweaverWeave);

            var repeated = CreateStubSpell(MagicSchool.WarMagic, DamageType.Cold);
            player.ApplyTechniqueSpellModifiers(repeated, 106.0);
            Assert.AreEqual(Player.SpellweaverRepeatIntensityMod, repeated.IntensityMod, 0.0001f);
            Assert.IsFalse(repeated.IsSpellweaverWeave);

            // Caster effect procs must not break the weave state
            var proc = CreateStubSpell(MagicSchool.WarMagic, DamageType.Cold);
            proc.IsCasterEffectProc = true;
            player.ApplyTechniqueSpellModifiers(proc, 107.0);
            Assert.AreEqual(1.0f, proc.IntensityMod, 0.0001f);
            Assert.AreEqual(106.0, player.LastSpellweaverTime);
        }

        [TestMethod]
        public void PinningShotArmingWindowAndConsumption()
        {
            var player = CreateStubPlayer(400, 400, CombatMode.Missile, TacticAndTechniqueType.None);
            Assert.IsFalse(player.PreparePinningShot(100.0)); // no missile weapon equipped

            // Equip a missile weapon
            var bow = (MissileLauncher)RuntimeHelpers.GetUninitializedObject(typeof(MissileLauncher));
            var bowBiota = new Biota
            {
                PropertiesInt = new Dictionary<PropertyInt, int>
                {
                    [PropertyInt.CurrentWieldedLocation] = (int)EquipMask.MissileWeapon,
                    [PropertyInt.ItemType] = (int)ItemType.MissileWeapon,
                },
            };
            BiotaBackingField.SetValue(bow, bowBiota);
            BiotaLockField.SetValue(bow, new ReaderWriterLockSlim());
            var bowGuid = new ObjectGuid(0x80000002);
            GuidBackingField.SetValue(bow, bowGuid);
            player.EquippedObjects[bowGuid] = bow;

            Assert.IsTrue(player.PreparePinningShot(100.0));
            Assert.IsTrue(player.IsPinningShotArmed(105.0));
            Assert.IsFalse(player.IsPinningShotArmed(111.0));

            Assert.IsTrue(player.ConsumePinningShot(105.0));
            Assert.IsFalse(player.IsPinningShotArmed(105.0));
            Assert.IsFalse(player.ConsumePinningShot(105.0));
        }

        [TestMethod]
        public void MissileStaminaScalingForRicochetAndPinningShot()
        {
            static void EquipHeavyBow(Player p)
            {
                var bow = (MissileLauncher)RuntimeHelpers.GetUninitializedObject(typeof(MissileLauncher));
                var bowBiota = new Biota
                {
                    PropertiesInt = new Dictionary<PropertyInt, int>
                    {
                        [PropertyInt.CurrentWieldedLocation] = (int)EquipMask.MissileWeapon,
                        [PropertyInt.ItemType] = (int)ItemType.MissileWeapon,
                        [PropertyInt.EncumbranceVal] = 1200,
                    },
                };
                BiotaBackingField.SetValue(bow, bowBiota);
                BiotaLockField.SetValue(bow, new ReaderWriterLockSlim());
                var bowGuid = new ObjectGuid(0x80000003);
                GuidBackingField.SetValue(bow, bowGuid);
                p.EquippedObjects[bowGuid] = bow;
            }

            var basePlayer = CreateStubPlayer(400, 400, CombatMode.Missile, TacticAndTechniqueType.None);
            EquipHeavyBow(basePlayer);
            var baseStamina = basePlayer.GetAttackStamina(PowerAccuracy.High);

            var ricochetPlayer = CreateStubPlayer(400, 400, CombatMode.Missile, TacticAndTechniqueType.Ricochet);
            EquipHeavyBow(ricochetPlayer);
            var ricochetStamina = ricochetPlayer.GetAttackStamina(PowerAccuracy.High);
            Assert.IsTrue(ricochetStamina > baseStamina, $"Expected Ricochet stamina ({ricochetStamina}) > base ({baseStamina})");

            ricochetPlayer.PinningShotArmedUntil = Time.GetUnixTime() + 10.0;
            var bothStamina = ricochetPlayer.GetAttackStamina(PowerAccuracy.High);
            Assert.IsTrue(bothStamina > ricochetStamina, $"Expected Ricochet + Pinning Shot stamina ({bothStamina}) > Ricochet alone ({ricochetStamina})");
        }
    }
}
