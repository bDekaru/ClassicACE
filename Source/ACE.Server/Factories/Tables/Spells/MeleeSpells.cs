using System.Collections.Generic;

using Microsoft.Extensions.Logging;

using ACE.Common;
using ACE.Common.Logging;
using ACE.Database.Models.World;
using ACE.Entity.Enum;
using ACE.Server.Factories.Entity;

namespace ACE.Server.Factories.Tables
{
    public static class MeleeSpells
    {
        private static readonly List<(SpellId spellId, float chance)> weaponMeleeSpells = new List<(SpellId, float)>()
        {
            ( SpellId.DefenderSelf1,     0.25f ),
            ( SpellId.BloodDrinkerSelf1, 1.00f ),
            ( SpellId.SwiftKillerSelf1,  0.30f ),
            ( SpellId.HeartSeekerSelf1,  0.25f ),
        };

        static MeleeSpells()
        {
            if(Common.ConfigManager.Config.Server.WorldRuleset == Ruleset.CustomDM)
            {
                weaponMeleeSpells = new List<(SpellId, float)>()
                {
                    ( SpellId.DefenderSelf1,     0.25f ),
                    //( SpellId.BloodDrinkerSelf1, 1.00f ),
                    //( SpellId.SwiftKillerSelf1,  0.30f ),
                    ( SpellId.HeartSeekerSelf1,  0.25f ),
                };
            }
        }

        public static List<SpellId> Roll(TreasureDeath treasureDeath)
        {
            var spells = new List<SpellId>();

            foreach (var spell in weaponMeleeSpells)
            {
                var rng = ThreadSafeRandom.NextInterval(treasureDeath.LootQualityMod);

                if (rng < spell.chance)
                    spells.Add(spell.spellId);
            }
            return spells;
        }
    }
}
